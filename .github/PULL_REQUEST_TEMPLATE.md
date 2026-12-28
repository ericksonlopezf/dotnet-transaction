## Description

Please include a summary of the change and which issue is fixed (if any).
Include relevant motivation and context.

## Affected Packages
Please check all packages that are affected by this PR:
- [ ] `EricksonLopez.Transaction` (Core)
- [ ] `EricksonLopez.Transaction.Abstractions`
- [ ] `EricksonLopez.Transaction.Analyzers`
- [ ] `EricksonLopez.Transaction.Dapper`
- [ ] `EricksonLopez.Transaction.EntityFrameworkCore`
- [ ] `EricksonLopez.Transaction.MariaDb`
- [ ] `EricksonLopez.Transaction.Mediator`
- [ ] `EricksonLopez.Transaction.MySql`
- [ ] `EricksonLopez.Transaction.Oracle`
- [ ] `EricksonLopez.Transaction.PostgreSql`
- [ ] `EricksonLopez.Transaction.Resilience`
- [ ] `EricksonLopez.Transaction.Result`
- [ ] `EricksonLopez.Transaction.Sqlite`
- [ ] `EricksonLopez.Transaction.SqlServer`
- [ ] `EricksonLopez.Transaction.Testing`

## Checklist

Before submitting this PR, please verify the following:
- [ ] I have performed a self-review of my own code.
- [ ] I have updated `CHANGELOG.md` under `## [Unreleased]` (if applicable).
- [ ] I have added/updated unit tests or integration tests.
- [ ] Local build passes with zero warnings (`dotnet build EricksonLopez.Transaction.slnx -c Release -warnaserror`, `CS1591 = 0`).
- [ ] Local tests pass (`dotnet test EricksonLopez.Transaction.slnx -c Release`) and Showcase passes (`dotnet run --project samples/Showcase/EricksonLopez.Transaction.Showcase.csproj -c Release -- --all`).
- [ ] Native AOT & trimming compliance preserved (`<IsAotCompatible>`, `<EnableTrimAnalyzer>`).
- [ ] All `src/` files adhere to `Count == 1` top-level type per file and `<ImplicitUsings>disable</ImplicitUsings>`.
- [ ] I verified compliance using `powershell -ExecutionPolicy Bypass -File .\scripts\verify-compliance.ps1`.
- [ ] Stryker mutation testing maintains the **95%** break threshold (`stryker-*-config.json`).
- [ ] Benchmarks confirmed no regressions (`verify-benchmark-gate.ps1`).
