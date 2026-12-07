using System.Text.Json.Serialization;

namespace Gust.Core.Devices;

public readonly record struct Rgb(
    [property: JsonRequired] byte R,
    [property: JsonRequired] byte G,
    [property: JsonRequired] byte B);
