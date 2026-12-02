# Bundled FFmpeg provenance

- Version: **9.1-full_build-www.gyan.dev**
- Upstream build page: https://www.gyan.dev/ffmpeg/builds/
- Downloaded archive: https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build-shared.7z
- Archive root: `ffmpeg-9.1-full_build-shared`
- Archive SHA-256: `6BC6F09CD4379ED914489728044C1E0115861A9D47F7A1C07D71B8BEC02708D7`
- Licenses: **GNU General Public License v3**. The unmodified upstream `LICENSE` is included.
- Corresponding FFmpeg source commit: https://github.com/FFmpeg/FFmpeg/commit/74e4393595

## Bundled runtime

Only `ffmpeg.exe` and the DLLs it needs at runtime are included. `ffplay.exe` and `ffprobe.exe` are intentionally excluded.

| File | SHA-256 |
| --- | --- |
| `ffmpeg.exe` | `D412D9E0370B8555F4A706442108761C11D9C874AB2881F35B27E653FD1C607E` |
| `avcodec-63.dll` | `681867C13355A458BFED0CD0308811947DBF7C0966980DA8BF6FC1D8E3BB3C12` |
| `avfilter-12.dll` | `D7A6EFC95A3299DAD4B1C1F46F45CF0A411864DF1C77F9E5845601B5835EDA10` |

The archive was checksum-verified before extraction. Executables and DLLs are unmodified. `README.txt` is the upstream build record and contains the complete build configuration and enabled library list. FFmpeg is launched by XY Hub as a separate process.

The largest bundled file is `avfilter-12.dll` at 103,058,432 bytes (98.3 MiB), below GitHub's 100 MiB single-file limit. The shared build is used instead of the 110,590,976-byte static executable for that reason.
