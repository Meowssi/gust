# Third-party notices

Gust's own code is under the MIT license (see `LICENSE`). A published `Gust.exe` also contains these libraries, unchanged, each under its own license. Their source is at the links below.

| Library | Version | License | Source |
| --- | --- | --- | --- |
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | https://github.com/Blacktempel/BlackSharp |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp | 2.6.4 | Apache-2.0, Copyright 2010-2025 James F. Bellinger | https://software.seekye.com/hidsharp |
| Mono.Posix.NETStandard | 1.0.0 | MIT, Microsoft | https://github.com/mono/mono |
| System.Management, System.ServiceProcess.ServiceController | 10.0 | MIT, Microsoft | https://github.com/dotnet/runtime |

A published `Gust-AI.exe` (the AI version) contains these as well:

| Library | Version | License | Source |
| --- | --- | --- | --- |
| Anthropic (C# SDK) | 13.17.0 | Apache-2.0, Anthropic | https://github.com/anthropics/anthropic-sdk-csharp |
| Microsoft.Extensions.AI.Abstractions | 10.5.1 | MIT, Microsoft | https://github.com/dotnet/extensions |
| three.js (3D view; only the files in `src/Gust/Ai/Web/vendor`) | 0.187.0 | MIT, Copyright 2010-2026 three.js authors | https://github.com/mrdoob/three.js |
| Draco decoder (as shipped with three.js) | glTF build | Apache-2.0, Google | https://github.com/google/draco |
| Microsoft.Web.WebView2 (SDK and loader) | 1.0.4370.26 | Microsoft, BSD-style, text below | https://www.nuget.org/packages/Microsoft.Web.WebView2 |

The 3D view also needs the Microsoft Edge WebView2 Runtime, which is part of Windows or installed from Microsoft; Gust does not include it. The 3D part models in `src/Gust/Ai/Web/parts` are Gust's own, made by the scripts in `art/parts`.

License texts:

- MPL-2.0: https://www.mozilla.org/MPL/2.0/
- Apache-2.0: https://www.apache.org/licenses/LICENSE-2.0
- MIT: https://opensource.org/license/mit

## Microsoft.Web.WebView2 license

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Protocol sources

The Thermaltake controller protocol (USB HID commands and replies) was learned from [MoshiMoshi0/TTController](https://github.com/MoshiMoshi0/TTController) (MIT) and from testing real controllers. Only facts about the protocol were used; no code was copied from it, and none from any GPL project (OpenRGB, linux_thermaltake_riing).
