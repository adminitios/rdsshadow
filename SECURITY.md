# Security and privacy

Use RDS Shadow only on systems and sessions you are authorized to administer.
It runs elevated and invokes the system mstsc executable on explicit user action.
Existing Windows permissions and RDS policies still apply; the application does
not change them. The default command requests control without a consent prompt;
whether this is permitted is determined by the server policy.

Settings contain account names, SIDs and custom display names. They are personal
data even though they contain no passwords. Keep the application folder writable
only by its administrators. Do not upload RdsShadow.settings.json, its backups,
logs, memory dumps or screenshots containing real users to public issues.

The application has no telemetry, updater, embedded passwords or service keys.
It reads the current Active Directory domain using the launching Windows identity;
this may require network access to the domain controller. WTS data are local.

The final WTS identity check reduces session-ID reuse risk, but mstsc accepts only
an ID, so a race between checking and launching remains. Builds are unsigned.
Windows runtime acceptance is pending for the initial candidate.

For a suspected vulnerability, use a private reporting channel offered by the
repository hosting platform if available. If none exists, request a private
contact without posting sensitive data or exploit details publicly.
