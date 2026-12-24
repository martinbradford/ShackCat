# Third-party notices

SCU-LAN101 is GPL-3.0 (see [LICENSE](LICENSE)). It includes or uses the following, under their own licences.

## TapoCSharp

`third_party/tapo-csharp`, a git submodule of https://github.com/martinbradford/tapo-csharp. Used by `ScuLan101.Server` to switch the radio PSU's TP-Link Tapo smart socket.

```
MIT License

Copyright (c) 2025 Martin Alderson
```

The full licence is in `third_party/tapo-csharp/LICENSE`.

TapoCSharp follows the Rust [tapo](https://github.com/mihai-dinculescu/tapo) crate:

```
MIT License

Copyright (c) 2022-2025 Mihai Dinculescu
```

Both are under the MIT licence:

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## YaesuAccScope and Yaesu_ACC_Spectrum

Both by Colin Campbell MM5AGM, from https://github.com/mm5agm/Yaesu_ACC_Spectrum. What each licence means for this project is in [docs/acc-spectrum-interface.md](docs/acc-spectrum-interface.md#licensing).

**YaesuAccScope 0.4.1** reads and decodes the spectrum data in `ScuLan101.Server`. It is the unmodified NuGet package, used as a separate file, `YaesuAccScope.dll`, which can be replaced with another version.

```
Copyright (C) 2026 Colin Campbell MM5AGM
Licence: LGPL-3.0-only
```

The licence is in [COPYING.LESSER](third_party/YaesuAccScope/COPYING.LESSER) and [COPYING](third_party/YaesuAccScope/COPYING). Building the server puts them, this file and our own licence in its `licences` folder. Keep that folder with any copy of the server you give to someone.

**Yaesu_ACC_Spectrum** is his ESP32-S3 firmware. Our Pico firmware's packet format, commands, status text and edge counts are ported from its `firmware/src/main.cpp`, in `main.c` and `edges.c` under `firmware/pico2w/src`.

```
Copyright (C) 2026 Colin Campbell MM5AGM
Licence: GPL-3.0
```

Those two files are therefore under version 3 of the GPL only, and so is the built firmware. The licence is in [LICENSE](LICENSE).
