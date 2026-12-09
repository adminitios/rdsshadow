# Contributing

Use synthetic users, SIDs and domains in tests and examples. Never commit runtime
settings, credentials, private infrastructure paths, build logs or generated binaries.
The repository contains C#, XML and JSON; Python/JavaScript linters are not
applicable. Build with warnings treated as errors and run the core checks:

```text
dotnet restore src/RdsShadow.csproj --locked-mode
dotnet build src/RdsShadow.csproj -c Release --no-restore
dotnet run --project tests/Tests.csproj -c Release
```

See README.md for Windows acceptance checks. Core tests on Linux do not validate
native Windows APIs. Contributions are licensed under the repository MIT license.
