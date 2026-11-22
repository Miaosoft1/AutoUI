# Contributing

1. Keep application-specific selectors, account data, credentials, screenshots and production URLs out of the public repository.
2. Preserve Window/UIA/Browser/OCR provider semantics. Do not silently fall back between incompatible selector types.
3. Add focused MSTest coverage for behavior changes. Use controlled windows, local pages, synthetic images and `TimeProvider`.
4. Run:

```powershell
dotnet test .\tests\Miaosoft.AutoUI.Tests\Miaosoft.AutoUI.Tests.csproj -c Release
dotnet build .\Miaosoft.AutoUI.slnx -c Release
dotnet pack .\src\Miaosoft.AutoUI\Miaosoft.AutoUI.csproj -c Release
```

Public API changes must update `README.md` and `docs\api.md`. Do not commit `private\`, credentials, cookies, browser profiles, logs or screenshots.
