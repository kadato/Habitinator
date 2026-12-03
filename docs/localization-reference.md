# UI text reference

## Resource tables

| Table | Used by |
| --- | --- |
| `Common` | Navigation, shared buttons, generic labels |
| `Auth` | Landing page, sign in, registration, password reset, privacy |
| `Board` | Board, cards, columns, timer, sync status, command palette |
| `Dialogs` | Every dialog under `Components/Dialogs` |
| `Settings` | Settings sections and preferences |
| `Ai` | Assistant drawer, composer, messages |
| `Stats` | Statistics, heatmaps, upcoming calendar |
| `System` | Text built in services, page titles, notifications, OAuth consent pages |

Each table has a matching property on `Loc`:

```razor
<nav aria-label="@Loc.Common["Main navigation"]">
    @Loc.Common["Board"]
</nav>
```

Read a string in C# with `Loc.Settings["Language"]`. For text with placeholders, pass the arguments: `Loc.System["Item {0} has no title.", n]`. The key is the English sentence, so it must match the neutral value exactly.

## Language selection

`AppCulture.SupportedLanguages` lists the languages. Add a language there after its satellite files exist.

The web host resolves the language in this order: the `.AspNetCore.Culture` cookie, `?culture=hu`, then `Accept-Language`. The `/api/culture?culture=hu&returnUrl=...` endpoint sets the cookie and redirects to the page.

The web app shows the picker in **Settings**, on the **General** tab. A change is a full page load, so the server and the browser agree on the language.

The server writes the resolved language to `<html lang>`. The WebAssembly client applies it before the first render.

MAUI follows the device language. It has no in-app picker yet.

## Size limit

`App.Web.Client.csproj` sets `InvariantGlobalization` to `false` and `BlazorWebAssemblyLoadAllGlobalizationData` to `true`. The first flag keeps ICU data, culture-aware formatting, and satellite resources available. The client needs the second because it applies the server's language before the first render. Without the full ICU data, Blazor refuses a culture change.

The published first-load transfer is about 4.7 MB against a 4.9 MB budget in `tools/wasm-size-budget/budget.txt`. The invariant English-only build was about 0.7 MB smaller. Do not turn invariant globalization back on while more than one language ships.

## Text that stays English

- The brand name, `Habitinator`.
- Log messages and exception text that only developers read.
- `SeoDefaults` meta text.
- AI tool results sent back to the language model, and the assistant system prompt.
- Wire formats: dates stored in the local store, JSON fields, MCP tool names, scope ids.
- Strings that are compared in code. Use a structured flag instead of matching display text, as the command palette does with `CommandItem.IsUrgent`.
