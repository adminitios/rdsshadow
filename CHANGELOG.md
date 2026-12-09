# Changelog

## 1.0.0 — unpublished release candidate

- Portable x64 Windows Forms application for local RDS administration.
- Domain and local account discovery, custom display names linked by SID.
- Session refresh every 15 seconds; active, idle, disconnected and offline states.
- Explicit mstsc shadow launch with session identity revalidation.
- Atomic settings replacement with a previous-version backup.
- Russian user interface; .NET Framework 4.7.2 target.
- MIT license. No bundled user mappings or credentials.

Compilation and portable core tests pass. Windows GUI, AD, WTS and actual
shadow control still require the manual acceptance checks in README.md.
