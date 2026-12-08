# Word AI-text estimate preview

The preview is disabled by default. It uses the MIT-licensed Ettin-68M ONNX detector released by Deckard618. The service uses Microsoft ONNX Runtime on the CPU and validates the checksum of each model asset at startup. Keep the upstream license and notice with downloaded model files. The separate ELD classifier screens for English before the detector runs. [Detector model and limitations](https://huggingface.co/Deckard618/textdet/tree/8b677e1bd3bc6421ae710352cda13ca65502147b) · [ONNX Runtime for Node](https://onnxruntime.ai/docs/get-started/with-javascript/node.html) · [ELD](https://github.com/nitotm/efficient-language-detector-js)

From the Git root, set up the preview and start the [Word server](../../apps/word/README.md#local-development-on-windows).

```powershell
npm ci --prefix services/ai-text --ignore-scripts
$env:TYPEON_WORD_AI_MODEL_DIR = & .\services\ai-text\Install-Model.ps1
```

For each account, set `AccountKeys__<id>` to the SHA-256 hex digest of that account's separate random access key. Give each eligible account an `AiTextTiers__<id>` value of `individual` or `organization`. A missing assignment or a value of `restricted` denies access. Changing these environment settings takes effect after restarting the local Word service.

| Entry point | Availability |
| --- | --- |
| Word for Windows, individual account | Preview with an explicit tier assignment |
| Word for Windows, organization account | Preview with an explicit tier assignment from the operator |
| Signed-out, unassigned, or restricted | Estimate unavailable |
| Languages other than English | Abstain when English cannot be confirmed |
| Other hosts and remote deployments | Outside this preview |

The server receives text only after the writer checks account access and explicitly requests an estimate. It accepts an estimate request only from the Word add-in origin at `https://localhost:43111`. It responds with signal counts and coverage, with no document text. It does not send text to a model provider. Results stay separate from Authorship and can provide feedback to the writer. A stronger signal does not establish authorship or justify a decision about a person.

The detector processes non-overlapping passages of 100 to 200 words. The preview uses a stronger threshold of 0.90 and a weaker threshold of 0.20 on the classifier's internal output, with the intervening range reported as uncertain. These thresholds do not give a percentage of AI-written text. Use the measured false-positive and detection rates in the [TASK-33 evidence](../../evidence/TASK-33-ai-text.md) when deciding where to enable the preview.
