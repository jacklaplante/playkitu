# Native recording engine

Windows x64 source and local development tooling for Playkitu. It builds the
in-process recording DLL, patched AWS Kinesis `kvssink` plugin, bounded decoded
media probe and offline tests. No Unity project, game assets, Steam installation,
account credentials or old dependency cache is needed to compile it.

## Build from a fresh clone or source archive

Install PowerShell 7, Git (patch application only; `.git` is not required), and
Visual Studio C++ x64 tools with a Windows SDK and the bundled CMake component.
CMake must be at least 3.20. Then run:
C# loader regression tests additionally use a .NET 6 SDK/runtime test host; this
host is not packaged into the Unity player or native runtime.

```powershell
pwsh -NoProfile -File native/prepare.ps1
pwsh -NoProfile -File native/build-credentials.ps1
pwsh -NoProfile -File native/test.ps1
```

Run these sequentially. Downloads are public HTTPS and verified against
`dependencies.json`; installers are extracted, never executed. Preparation uses
explicit local SDK source paths instead of upstream automatic dependency fetches.
`prepare.ps1 -Offline` requires a complete previously downloaded, hash-verified
cache; `-SourcesOnly` stops before patching/building. Build parallelism is bounded
to two (NMake may build serially). No global PATH, installation, registry or
toolchain setting is changed. Outputs, downloads, logs and test media stay under
ignored `native/private/`. These paths may be large and are never source exports.

The local runtime is `native/private/runtime/`. `inventory.json` enumerates the
actual x64 PE dependency closure; `credential-provider.json` and
`synthetic-runner.json` bind source/patch hashes. Packaging verifies required
exports, rejects the offline SDK transport and checks every copied dependency.
The package is a **local development artifact, not an approved binary release**.
See [redistribution status](REDISTRIBUTION.md).

## Trust and compatibility

The C ABI layouts remain unchanged. `sbrec_runner_trusted_region_version()` must
return 1; the public managed loader rejects a missing/unknown capability and
releases its CREATED owner. The existing no-argument version delegate is reused
for IL2CPP. Native start reads only `PLAYREEL_AWS_REGION` via the Windows API,
validates its bounded ASCII spelling and copies it before credential/global
ownership or worker creation. There is no region default and no fallback to
ambient `AWS_REGION` or endpoint overrides. Unity's exclusive environment lease
sets the value from immutable developer trust and retains it through retirement.

The old `sbrec_` export names and DLL name are retained for ABI compatibility.
Those symbol names do not identify a deployment, account or trust policy. The
decoded probe's neutral schema kind is `playreel.decoded-media-probe`.

The SDK keeps its existing 1 ms AV ordering mode. Only the common UTC translation
offset is aligned to that grid; relative PTS/DTS and frame spacing are preserved.
Submitted observation uncertainty includes a conservative 1 ms UTC mapping bound.
Source-scheduling uncertainty is a different measurement and remains unchanged.

## Tests and local tools

### Hardware encoder startup checks

Hardware Media Foundation registration does not establish usable encoding. A
verified RX 7800 XT driver accepted two input frames, emitted no encoded video,
and hung during teardown; the same machine's integrated hardware encoder worked.
Before creating the recording pipeline, the native worker now checks available
hardware H.264 factories in isolated, generated-only `native-proof.exe` processes.
The first factory that emits video/audio and exits cleanly is used for capture.
No desktop, game, microphone, AWS SDK sink or credentials enter these checks.
A passing check proves that the encoder started with the generated workload.

Each candidate has at most five seconds, the whole selection has ten seconds,
and at most four hardware factories are attempted. Existing recording startup
deadlines still apply. Cancel/stop kills only this generated-only process job,
including any plugin scanner it owns; it never terminates the live SDK worker.
If no candidate passes, initialization fails. Checks add startup latency,
especially when the first driver stalls.

The recording DLL and `bin/native-proof.exe` must be updated together. The
packager inventories both and records encoder-selection source/helper hashes.
`-HarnessDirectory` selects the matching build directory when packaging an
isolated native build. `check-encoder` is an internal generated-only child mode;
run it through a bounded parent because an unhealthy driver can also hang on exit.

`native-encoder-selection-tests` exercises real child success/rejection, timeout,
cancellation, credential-environment isolation, alternate selection and fixed
budgets. Affected hardware also needs the real `run.ps1 -Mode Encode` check and
the existing configured external-input/SDK fixture; passing process-policy tests
alone does not reproduce a driver stall.
`test.ps1 -GeneratedMedia` also encodes at the minimum supported 1 FPS through
real candidate selection. That probe generates two seconds at the configured
rate so it can verify two output frames without changing the five-second limit.

### Proton software fallback

When the Windows player runs under Wine or Proton and no Media Foundation pair
passes the startup check, it can use the packaged OpenH264 and VO AAC encoders.
The runner reserves up to five seconds of the existing ten-second selection
budget for a generated check of both software tracks. The game pipeline uses
the same AVC and AAC-LC output formats and the configured bitrate and GOP.
On Windows the runner requires Media Foundation. The software path uses CPU time
while the game is running, so measure performance on Steam Deck hardware.
`test.ps1 -GeneratedMedia` checks the packaged software pair with the Media
Foundation plugin removed from the private test registry.

`test.ps1` runs source patch checks, configuration, region/start ownership, clock
unit, credential/signing/redaction and lifecycle regressions without capture,
Steam, Unity, real credentials or cloud sockets. Its optional `-GeneratedMedia`
also runs the existing actual SDK interception with generated video/audio and
offline decoding. This needs the pinned Media Foundation/GStreamer encoders and
appropriate Windows hardware; it does not open a microphone or recording device.
The intercepted plugin and negative capability DLL are test-only and never enter
the runtime package. Results are JSON and logs in unique ignored directories.

For patch setup changes alone, run `pwsh -NoProfile -File native/test-patches.ps1`.
It uses small copies of the prepared SDK sources to check fresh Git checkouts,
archive layouts, repeated application, CRLF input and rejected-source integrity;
it does not rebuild the native runtime. Patching resolves the enclosing Git root
so Git cannot silently skip absolute SDK paths from a nested working directory.

`test-clock.ps1` exercises generated timing/selected-frame decode separately;
`test-lifecycle.ps1` includes a prior-defect negative control. Shared historical
synthetic fixtures live only in `../tests/fixtures/` and are not fresh runtime
evidence. Tests do not establish live recording, clean-machine support or physical
capture/log synchronization.

`run.ps1 -Region <trusted-region> -Mode Probe|Encode|Decode` is the bounded
generated-media console wrapper, not a cloud uploader. `probe-media.ps1` decodes
an explicitly supplied local media file. Neither selects physical capture input.
Public trust/account validation remains in the managed/service layers.
