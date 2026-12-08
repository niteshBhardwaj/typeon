# Word source library

Configure a UTF-8 JSON file with a `name` and one to 100 `sources`. Each source needs a unique lowercase `id`, a `rights` statement confirming authorized redistribution, `text` up to 32,000 UTF-16 units, and a CSL `item` with a title and a type of `webpage`, `book`, or `article-journal`. The full input file is capped at 512 KiB. Optional metadata includes authors, a publication date, a publisher or container title, volume, issue, pages, and an HTTPS source link. [Synthetic example](../../fixtures/source-matches/authorized-corpus.json)

The server makes the configured corpus available to Word through a read-only HTTPS route. The endpoint is available to callers who can reach the Word origin. The supplied fixture is original test text. Use material whose terms allow this distribution.

## Citation formatting

The service uses citeproc-js 2.4.63, © Frank Bennett, under CPAL-1.0. citeproc-js implements the Citation Style Language. [Processor source and attribution terms](https://github.com/Juris-M/citeproc-js/blob/master/CPAL) · [Citation Style Language](https://citationstyles.org/)

The checked-in APA 7, MLA 9, and Chicago 18 (notes and bibliography) styles and the English (US) locale retain their upstream attribution under CC BY-SA 3.0. The upstream revisions are listed in `csl/revisions.json`. TypeOn modified the APA style to omit the retrieval label when the available metadata has no retrieval date. The modified file is available under the same license. [CSL styles](https://github.com/citation-style-language/styles) · [CSL locales](https://github.com/citation-style-language/locales) · [APA reference guidance](https://apastyle.apa.org/instructional-aids/creating-reference-list.pdf) · [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/)
