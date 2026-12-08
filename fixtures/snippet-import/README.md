# Bulk snippet import format

Choose **Import JSON file** in the Windows Snippets manager. The selected collection receives the import. Shared collections require editor access.

The template is a UTF-8 JSON object with exactly two properties. Set `schemaVersion` to `1` and put between one and 100 records in `snippets`. Each record has three strings named `name`, `keyword`, and `template`. Use the same name, keyword, and template syntax as the picker’s **New snippet** form. JSON escapes apply first, so a literal template backslash is written as `\\` in the file. Files can be up to 512 KiB. [Mixed-validity example](mixed-validity.json)

The report numbers records from 1 in file order. The first valid record for each keyword wins within the file, using a case-insensitive comparison. Later valid records with the same keyword are rejected as duplicates. An identical snippet already in the collection is accepted and reuses its ID. A keyword that belongs to a different snippet is rejected. Existing entries keep their content, and new entries fit within the collection’s 100-snippet limit.

A malformed file or unsupported schema is rejected before any records are written. In a well-formed file, rows with invalid fields, conflicts, or excess capacity are rejected independently. The service commits the accepted new rows together. Importing the same file into an unchanged collection reports the same accepted and rejected rows and reuses the accepted IDs.

**Undo import** removes the entries created by the latest import as one operation. It preserves entries that were already present, as well as unrelated later edits. The importing account can undo its latest batch if all of its new entries are still unchanged. If any changed, undo is rejected without removing any entries. The receipt survives restart. Reimport the same file to retrieve the receipt while it remains current.
