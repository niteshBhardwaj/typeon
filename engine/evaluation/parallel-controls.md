# Multilingual routing audit

Run `node engine/evaluation/parallel-controls.mjs <directory>` after building the release Wasm checker. The evaluator reads only local files. It reports file hashes, language counts and suggestion counts without copying any sentences into the report.

Use the [Universal Dependencies parallel treebanks](https://universaldependencies.org/contributing/parallel.html) at tag `r2.15`. Each [language repository](https://github.com/UniversalDependencies/UD_English-PUD/tree/r2.15) supplies a file named `<code>_pud-ud-test.conllu`. Keep the original filenames and consult each treebank's license. The run used Czech, German, English, Spanish, Finnish, French, Hindi, Indonesian, Italian, Japanese, Korean, Polish, Portuguese, Swedish and Turkish, 1,000 sentences each. Only the original sentence text is submitted to the checker. The locale stays en-US with automatic detection.

## 16 December 2026

| Outcome | Original | Revised |
| --- | ---: | ---: |
| Matches treebank language | 7,558 | 12,496 |
| Other language label | 1,627 | 201 |
| Undetermined | 5,815 | 2,303 |
| Sentences with correctness suggestions | 255 | 73 |
| Sentences with clarity suggestions | 11 | 14 |

The original checker hash starts with `94db75054bee` and the revised hash starts with `8222d265a55b`. The same inputs informed the changes and the rerun, so treat them as regression data. A treebank label can differ from the language of a quotation or name. These sentences have no gold correction labels. A flag is not necessarily an error. The counts cannot establish correction precision, recall or clarity quality.

Czech sentences classified as Spanish fell from 636 to one. French matches fell from 906 to 897. Finnish had the lowest revised coverage at 433 matches. Further work should check ambiguous short phrases and test unseen examples independently before extending the rules.

### Finnish and French follow-up

Checker `a66308afd78b` adds common Finnish and French vocabulary markers. On the
same data, Finnish matches rose from 433 to 651 and French from 897 to 918.
The other 13 languages retained their match counts. Of 15,000 sentences,
12,735 matched, 197 received another label and 2,068 were undetermined.
There were 70 sentences with correctness suggestions and 14 with clarity
suggestions. These are repeat measurements on the development inputs.
