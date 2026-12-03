# Add or change UI text

User-facing text lives in `src/App.Shared.RCL/Localization/*.resx`. The neutral files hold English. The `*.hu.resx` satellites hold Hungarian. A key missing from a satellite falls back to the English text. An unknown key returns the key itself.

Each area of the app has its own table. The table list and the `Loc` API are in the [UI text reference](localization-reference.md).

## Add or change a string

1. Add the key and value to the neutral `.resx` file. `resx.py add` merges, sorts, and escapes the file:
   ```bash
   printf 'New text\tNew text\n' > /tmp/strings.tsv
   python3 scripts/localization/resx.py add src/App.Shared.RCL/Localization/Settings.resx /tmp/strings.tsv
   ```
2. Add the translation to every satellite file, such as `Settings.hu.resx`.
3. Reference the key in code as `Loc.<Table>["New text"]`.
4. Check for missing keys, unused keys, and incomplete satellites:
   ```bash
   python3 scripts/localization/resx.py check .
   ```

`LocalizationTests` checks that every table is embedded in the assembly and that each neutral table ships a satellite for every supported language. It also checks that the neutral and satellite files have the same keys. CI runs `resx.py check` and the tests.

To add a language, create its satellite files first, then list the language in `AppCulture.SupportedLanguages`. The [UI text reference](localization-reference.md#language-selection) covers the resolution order and the size budget.
