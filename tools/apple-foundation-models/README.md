# Apple on-device inference helper

This optional Worker adapter targets the arm64 macOS 27 FoundationModels SDK. The private development registry exposes a disabled descriptor with local funding. Acquisition fails before a helper starts. Other platforms build the managed Worker without Apple frameworks or Swift. The native binary is built separately for verification.

Run the non-generating check from the repository root:

```sh
python3 -I -B scripts/verify-v02.py --only native-apple-foundation-models
```

It requires the host's installed command-line tools and SDK. It compiles the helper with warnings treated as errors, queries model availability with an empty environment and exercises two malformed frames without a request body. The managed protocol tests in `sdk-Workflows` dispatch to a synthetic process. An optional helper outside the shipping composition is insufficient for a live acceptance receipt.

## Request and effect boundary

The worker requires an absolute helper path, a SHA-256 digest, the host's expected OS build and a recognised SDK model variant. It copies up to 4 MiB of executable bytes to a private temporary directory, verifies the digest and executes that copy with working directory `/` and an empty environment. The worker uses binary pipes and starts one process per request. The helper accepts a single length-prefixed JSON request of at most 32 KiB, checks its OS build and variant and creates a new session for the fixed general `SystemLanguageModel.default`. Its tool list is empty and tool calling is disallowed. The helper has no APIs for workspaces, source-control operations, provider selection, cloud models, tools or publication.

The limits are 4,096 UTF-8 prompt bytes, 2,048 prompt tokens checked by the native tokenizer and 512 requested output tokens. The accepted text limit is 16,384 UTF-8 bytes. A model-service input total could include overhead beyond the measured prompt tokens. The worker rejects an over-limit total, preserving the attributable native counters it received. The caller's timeout can shorten the 30-second execution deadline. Closing the input pipe cancels the Swift task. The worker allows a one-second grace period, then requests process-tree termination and waits at most one more second. A 35-second native alarm also bounds the helper after parent loss. These limits apply to the client process. Native service memory, system-wide contention, cleanup latency and cancellation of in-flight on-device compute require independent deployment evidence. An empty environment restricts credential inheritance. The helper and OS service still run with their service identities and their filesystem and system-service access requires review.

The parent bounds stdout at 128 KiB and stderr at 8 KiB and never forwards raw diagnostics. It checks response identity, OS, variant, request nonce, output size and inclusive token totals. The native counters come from the single response's `usage.input` and `usage.output`, including cached and reasoning breakdowns. Lost, cancelled, malformed or unattributed responses carry unknown usage. Querying availability does not exercise the counters.

## Model identity and reference evidence

Apple describes the system model as an on-device base model and ties updates to OS generations. The SDK exposes a variant and display name. The installed SDK supplies two comparable public variants, `core3` and `coreAdvanced3`. No immutable model-weights digest or selectable weight revision was established in this interface. An OS build plus a recognised variant can identify the public runtime configuration. Equivalence to exact model weights would require separate evidence. [Apple SystemLanguageModel documentation](https://developer.apple.com/documentation/foundationmodels/systemlanguagemodel)

On macOS 27.2.1 (26B131), Apple Swift 6.4.2 compiled the native code successfully. Under the empty-environment probe, the model reported available, its display name was empty and it matched neither known variant. The helper reports `unknown` and denies a generation request with an unrecognised variant before tokenization. The helper, SDK and synthetic tests provide no proof of actual dispatch, service cancellation, memory limits, quality, live usage or external effect isolation. A recognised model identity, independently verified local-only and resource boundaries, reviewed route evidence and separate operator inference authority remain prerequisites.
