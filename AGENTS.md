# AGENTS.md

Guidelines for coding agents working in Habitinator to keep local CPU, RAM, and wall-clock usage low.

## Compute-Aware Build and Test Defaults

This repo is often developed on a memory-constrained WSL2 host (9.7 GiB RAM across 14 threads). Default to the narrowest possible target and cap MSBuild parallelism.

- **Build the narrowest `.csproj`**, not `Habitinator.slnx` or `Habitinator.CI.slnf`, unless you changed a shared contract or `Directory.Build.*`.
- **Skip restore and analyzers during inner-loop edits:**
  ```bash
  dotnet build <path/to/Project.csproj> --no-restore -m:4 -p:RunAnalyzers=false
  ```
- **Run one strict check before finishing** (or rely on `CI` / `Release` / `-p:EnableSonarAnalyzer=true`):
  - `Directory.Build.props` disables `SonarAnalyzer.CSharp` and `EnforceCodeStyleInBuild` on local `Debug` builds and disables `SonarAnalyzer.CSharp` and XML doc generation on `*Tests` projects.
  - Passing `-c Release` or `-p:EnableSonarAnalyzer=true` re-enables full strictness.
- **Always pair `dotnet test` with `--no-build --no-restore`** when binaries were just built, and use `--filter` during iteration:
  ```bash
  dotnet test tests/App.Shared.Tests/App.Shared.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~<TestName>"
  ```
- **Never run `App.MAUI` builds** unless you are editing `src/App.MAUI/` (its `obj/` cache exceeds 1 GB and pulls Android tooling).
- **Avoid stacking heavy sidecars** (SonarQube Docker container, Playwright Chromium, `AppHost`, and full solution builds) at the same time. Shut down lingering build servers with `dotnet build-server shutdown` if RAM gets tight.
- **Avoid polling background tasks or `gh run watch` loops.** Wait for completion notifications instead.

## Pre-Commit Hook

`.githooks/pre-commit` formats only staged `.cs` files against `Habitinator.CI.slnf` (or `Habitinator.slnx` if `src/App.MAUI/` is staged), builds in `Debug` with `--no-restore -m:4`, and runs affected unit tests. Override with `PRECOMMIT_CONFIG=Release` when needed.
