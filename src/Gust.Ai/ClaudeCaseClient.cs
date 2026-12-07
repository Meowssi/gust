using System.Text;
using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace Gust.Ai;

/// <summary>
/// The one network call Gust makes, and only in the AI build, when the user presses the button: the Claude API, with the user's own
/// key. The address is fixed and the key is given explicitly, so no environment variable can point the call elsewhere or add another
/// credential; the SDK's tracing is off, its headers describing this PC are removed, and redirects are not followed. Refusal
/// fallback is the API's default routing.
/// </summary>
public sealed class ClaudeCaseClient : ICaseModelClient
{
    public const string ModelId = "claude-opus-5-5";
    public const string Address = "https://api.anthropic.com";
    public const int MaxTokens = 32_000;
    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    private readonly string _key;
    private readonly HttpMessageHandler? _server;

    /// <param name="server">For tests only: a fake server in place of the network.</param>
    public ClaudeCaseClient(string apiKey, HttpMessageHandler? server = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _key = apiKey.Trim();
        _server = server;
    }

    public async Task<string> AskAsync(string system, string user, CancellationToken cancel)
    {
        using var http = new HttpClient(
            new RemovePcHeaders(_server ?? new SocketsHttpHandler { AllowAutoRedirect = false }), disposeHandler: _server is null)
        {
            Timeout = Timeout.InfiniteTimeSpan, // the SDK's own timeout below applies instead
        };
        var options = new ClientOptions
        {
            ApiKey = _key,
            BaseUrl = Address,
            MaxRetries = 1,
            Timeout = TimeSpan.FromMinutes(8),
            OpenTelemetry = false,
            HttpClient = http,
        };

        var parameters = new MessageCreateParams
        {
            Model = ModelId,
            MaxTokens = MaxTokens,
            System = system,
            Betas = [FallbackBeta],
            Fallbacks = new Default(),
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.High,
                Format = new BetaJsonOutputFormat { Schema = CasePrompt.Schema },
            },
            Messages = [new BetaUserMessageParam { Content = user }],
        };

        BetaMessage message;
        try
        {
            var client = new AnthropicClient(options);
            message = await client.Beta.Messages.CreateStreaming(parameters, cancel).Aggregate().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Explain(ex);
        }

        if (message.StopReason?.Raw() == "refusal")
            throw new CaseModelException("Claude would not answer this list.", "refusal");
        if (message.StopReason?.Raw() == "max_tokens")
            throw new CaseModelException("The answer was cut off before it finished. Press the button to try again.", "max_tokens");

        var text = new StringBuilder();
        foreach (var block in message.Content)
        {
            if (block.TryPickFallback(out _)) text.Clear(); // a declined partial answer from before the fallback model took over
            else if (block.TryPickText(out var t)) text.Append(t.Text);
        }
        return text.ToString();
    }

    /// <summary>The SDK describes the operating system, processor and runtime in "x-stainless-" headers. Gust sends none of that.</summary>
    private sealed class RemovePcHeaders(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            foreach (var name in request.Headers.Select(h => h.Key)
                         .Where(k => k.StartsWith("x-stainless-", StringComparison.OrdinalIgnoreCase)).ToList())
                request.Headers.Remove(name);
            return base.SendAsync(request, cancel);
        }
    }

    private CaseModelException Explain(Exception ex)
    {
        var status = ex is AnthropicApiException api ? $" {(int)api.StatusCode}" : "";
        var log = ex.GetType().Name + status; // never the message: the log gets no text that came from the request or the reply
        var words = ex switch
        {
            AnthropicUnauthorizedException => "Anthropic did not accept that API key. Check it, or use \"Forget key\" and paste a new one.",
            AnthropicForbiddenException => "That API key is not allowed to do this.",
            AnthropicNotFoundException => "That API key has no access to the model Gust uses.",
            AnthropicRateLimitException => "Anthropic is rate limiting that key. Wait a minute, then try again.",
            AnthropicBadRequestException bad => "Anthropic refused the request: " + Safe(bad.ApiMessage),
            Anthropic5xxException => "Anthropic's service is busy or down. Try again later.",
            AnthropicSseException => "Anthropic stopped part way through the answer. Try again.",
            AnthropicIOException or HttpRequestException or IOException => "Could not reach Anthropic. Check your internet connection.",
            OperationCanceledException or TimeoutException => "Claude took too long to answer. Try again.",
            _ => "The request failed. Try again.",
        };
        return new CaseModelException(words, log);
    }

    /// <summary>A server message for the window: cut short, and with the key blanked in case it is echoed back.</summary>
    private string Safe(string? message)
    {
        var m = (message ?? "").Replace(_key, "(your key)", StringComparison.Ordinal).ReplaceLineEndings(" ");
        return m.Length == 0 ? "no reason given." : m.Length <= 200 ? m : m[..200] + "…";
    }
}
