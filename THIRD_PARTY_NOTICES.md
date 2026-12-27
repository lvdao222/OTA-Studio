# Third-Party Notices

## MobileModels model index

OTA Studio's bundled Chinese/English searchable model index is generated from:

- Project: <https://github.com/KHwang9883/MobileModels>
- Source commit: `edc8a18e215bf7f81eb50ab7285a3305312e6b54`
- License: Creative Commons Attribution-NonCommercial-ShareAlike 4.0 International
- Bundled data file: `src/OtaStudio.App/Resources/model_index.json`

The generated model index is a derivative dataset and is distributed under the same
CC BY-NC-SA 4.0 license. Attribution is provided in the application and in this file.
The full license text is distributed in `third_party/MobileModels-LICENSE.txt`.

When automatic source updates are enabled, OTA Studio also downloads the six upstream
OPPO / OnePlus / realme Markdown files listed in MobileModels and rebuilds this index
locally. The downloader tests jsDelivr nodes and GitHub Raw in parallel and uses the
fastest healthy source. A validated update is written to the user's application data
directory and does not replace the embedded fallback.

This data license applies to the generated model index, not to OTA Studio's original
source code, which is licensed under the MIT License in `LICENSE`.

## .NET runtime components

- `Microsoft.Data.Sqlite`: MIT License, used for read-only access to Neat Download Manager's local database.
- `SharpZipLib` and `SharpCompress`: MIT License, used only to decompress `xbl_config` payload operations.
- `System.Buffers`, `System.Memory`, and `System.Runtime.CompilerServices.Unsafe`: MIT License, transitive runtime support for archive decompression.
- `SQLitePCLRaw` and SQLite: Apache License 2.0 / SQLite public-domain terms.
- `Costura.Fody` and `Fody`: MIT License, used only at build time to embed managed dependencies in the WPF executable.
- Microsoft .NET Framework 4.8 and WPF are provided by the operating system or installed by the user from Microsoft's official download page.

License texts are distributed as `third_party/SharpZipLib-LICENSE.txt`,
`third_party/SharpCompress-LICENSE.txt`, and
`third_party/dotnet-runtime-LICENSE.txt`.

## OnePlus ARB Checker

OTA Studio reads the public ARB database published by OnePlus ARB Checker for
anti-rollback status matching. If a selected full OTA is absent from that index,
OTA Studio independently performs HTTP Range reads, parses the Android update
payload and rebuilds `xbl_config` in memory to read its OEM ARB record.

- Project: <https://github.com/Bartixxx32/Oneplus-antirollchecker>
- Public database: <https://oparb.pages.dev/database.json>
- Mirrored database: `data/database.json` from the upstream repository
- Referenced source revision: `a4252d1f05e285a35bc707f76335012d9838bc47`
- Usage: runtime HTTP lookup, automatic mirror synchronization, local caching, and an
  independent C# implementation of the documented remote ZIP / Android payload ARB
  inspection flow.

OTA Studio does not copy or bundle the project's source code. The cloned repository
did not contain an explicit license file at the referenced revision; attribution is
provided here and in the application, and redistribution of the database remains
subject to the upstream project's terms.

Automatic source updates probe jsDelivr and GitHub Raw, choose the fastest reachable
mirror, validate the downloaded files, and retain the last valid local cache if all
sources fail.

## oplus-ota

OTA Studio depends on `oplus-ota` at commit `b511e9300400985403c69e08a5ca089e8b4bac6a`.

- Project: <https://github.com/fishing-agents/oplus-ota>
- License: Apache License 2.0
- Usage: OPPO Component OTA v3 encrypted protocol and bundled OPPO / OnePlus / realme device catalog.

The dependency's OTA query protocol and catalog data derive from OTA Pulse by RemuruSama:

- Project: <https://github.com/RemuruSama/OTA-Pulse>
- License: Apache License 2.0

The full Apache License 2.0 text is distributed in `third_party/oplus-ota-LICENSE.txt`.

## Reference catalog

OTA Studio optionally reads the public, read-only catalog at:

- <https://roms.danielspringer.at/index.php?view=ota>
- API: <https://roms.danielspringer.at/api/ota.php>

The catalog is used only for model discovery and complete-package metadata fallback. Download URLs are revalidated against the official OTA domain allowlist before use.

