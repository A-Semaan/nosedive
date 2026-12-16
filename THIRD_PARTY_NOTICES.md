# Third-party notices

Nosedive is a fork of [Freefall](https://github.com/walidboulanouar/freefall)
by walidboulanouar, used under the MIT License (see `LICENSE`). Not affiliated
with Freefall or OpenAI.

This file lists the open-source components that Nosedive ships or installs, and
their licenses. The Windows app shows this file under **About → Open-source
licenses**. No component is under the GPL, AGPL or LGPL.

## Windows app (`clients/windows-dotnet`, bundled in the release zips and MSI)

| Component | Version | License | Source |
|---|---|---|---|
| .NET runtime, WPF, Windows Forms (self-contained builds) | 10.0 | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf, https://github.com/dotnet/winforms |
| Windows SDK projections for .NET (Microsoft.Windows.SDK.NET) | 10.0.22621 | MIT | https://github.com/microsoft/CsWinRT |
| FlaUI.Core, FlaUI.UIA3 | 5.0.0 | MIT, Copyright (c) 2016-2024 FlaUI contributors | https://github.com/FlaUI/FlaUI |
| Interop.UIAutomationClient | 10.19041.0 | MIT, Copyright (c) 2019 Roman | https://github.com/Roemer/UIAutomation-Interop |
| NAudio.Core, NAudio.Wasapi | 3.3.0 | MIT, Copyright (c) Mark Heath and contributors | https://github.com/naudio/NAudio |
| Vortice.Direct3D11, Vortice.DXGI, Vortice.DirectX | 3.9.0 | MIT, Copyright (c) Amer Koleci and contributors | https://github.com/amerkoleci/Vortice.Windows |
| Vortice.Mathematics | 2.1.0 | MIT, Copyright (c) Amer Koleci and contributors | https://github.com/amerkoleci/Vortice.Mathematics |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta | MIT | https://github.com/SharpGenTools/SharpGenTools |
| System.Management | 8.0.0 | MIT | https://github.com/dotnet/runtime |
| System.Numerics.Tensors | 9.0.0 | MIT | https://github.com/dotnet/runtime |
| Microsoft.Web.WebView2 (WebView2 SDK) | 1.0.4402.50 | BSD-3-Clause, Copyright (C) Microsoft Corporation | https://www.nuget.org/packages/Microsoft.Web.WebView2 |
| React, React DOM, scheduler (built into the interface) | 19 | MIT, Copyright (c) Meta Platforms, Inc. and affiliates | https://github.com/facebook/react |

The window uses the Microsoft Edge WebView2 Runtime that comes with Windows 11; Nosedive
doesn't ship it.

Build-time only (not shipped): Vite, @vitejs/plugin-react and TypeScript (MIT /
Apache-2.0) that build the interface in `clients/windows-dotnet/ui`; Microsoft.Windows.CsWin32 (MIT) and the Win32
metadata it reads (Microsoft.Windows.SDK.Win32Metadata, Win32Docs,
WDK.Win32Metadata; Windows SDK license), xUnit v3 and the .NET test SDK
(Apache-2.0 / MIT), and the WiX Toolset v5 (MS-RL) that builds the MSI. The
MS-RL covers WiX itself, not the installers it produces.

## Brain (`src/freefall`, installed with `uv sync` from `uv.lock`, not bundled)

| Component | License |
|---|---|
| Freefall (the brain this fork keeps) | MIT |
| mcp | MIT |
| anyio, annotated-types, attrs, httpx-sse, jsonschema, jsonschema-specifications, mss, pydantic, pydantic-core, pydantic-settings, pyjwt, referencing, rpds-py, typing-inspection, h11 | MIT |
| cffi | MIT-0 |
| pillow | MIT-CMU |
| click, httpcore, httpx, idna, pycparser, python-dotenv, sse-starlette, starlette, uvicorn, websockets | BSD-3-Clause |
| cryptography | Apache-2.0 OR BSD-3-Clause |
| msgpack, python-multipart, python-socks | Apache-2.0 |
| typing-extensions | PSF-2.0 |
| pywin32 (Windows only) | PSF-2.0 |
| certifi | MPL-2.0 (used unmodified as a CA bundle; weak, file-level copyleft) |

Optional extras (`voice`, `local-stt`) add permissive packages only
(onnxruntime MIT, numpy BSD-3-Clause, sounddevice MIT with PortAudio MIT,
protobuf BSD-3-Clause, sympy BSD-3-Clause). Exact versions are pinned in
`pyproject.toml` and `uv.lock`.

## MIT License text (applies to every MIT component above)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

Full license texts of Apache-2.0, BSD-3-Clause, PSF-2.0, MPL-2.0 and MIT-CMU
are at https://spdx.org/licenses/ and in each package's distribution.
