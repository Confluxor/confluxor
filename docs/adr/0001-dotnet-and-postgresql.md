# ADR 0001 · .NET 10 and PostgreSQL 17

**Status** Accepted. SDK selection is implemented. Persistence is planned.

Target .NET 10 and select the stable 10.0 SDK through [global.json](../../global.json). This keeps SDK selection consistent when newer SDKs are present. Use Bash and Homebrew for the Apple Silicon baseline, with portability for other environments handled separately.

Choose PostgreSQL 17 for durable job state and reviewed evidence. Transactions and relational constraints support consistent scheduler state and recovery. The initial host can run PostgreSQL locally, and the offline tests run independently of it. Schema, migrations and concurrency controls belong to the persistence phase.
