# Third-party notices

BG3 Mod Maker uses the following work by others. Each stays under its own licence.

| Component | Used for | Licence | Where it comes from |
|---|---|---|---|
| LSLib (Norbyte) | Reading and writing the game's files | MIT | Downloaded from <https://github.com/Norbyte/lslib/releases> by `get-dependencies.ps1`; its managed libraries are part of the installed app |
| granny2.dll | Opening the game's compressed model files | Proprietary (RAD Game Tools / Epic Games Tools) | **Not part of this repository or of the installer.** Fetched on the user's computer from LSLib's official release, which carries it |
| Microsoft Edge WebView2 SDK | The app window | BSD-style, see `third_party/webview2/LICENSE.txt` | <https://www.nuget.org/packages/Microsoft.Web.WebView2> |
| three.js | The 3D preview | MIT | npm |
| React, React DOM | The screens | MIT | npm |
| BCnEncoder.NET | Writing DDS textures | MIT / Unlicense | NuGet |
| System.Drawing.Common | Drawing icons | MIT | NuGet |
| K4os.Compression.LZ4, ZstdSharp, SharpGLTF, OpenTK.Mathematics, Newtonsoft.Json | Shipped with LSLib | MIT / BSD | With LSLib |
| vgmstream | Playing the game's voice lines | ISC-style | **Not included.** Fetched from <https://github.com/vgmstream/vgmstream/releases> only when the user asks for it |
| .NET runtime | Running the engine | MIT | Bundled by `dotnet publish` |

Baldur's Gate 3 is © Larian Studios; Dungeons & Dragons and the Forgotten Realms are © Wizards of the Coast.
No game files are included.
