# ADR 0004 · Independent quota and monetary accounting

**Status** Accepted. The Core quota types and Codex parsing are implemented. Durable metering and enforcement are planned.

Represent subscription windows, Codex usage credits, rate-limit reset grants and monetary API credits independently. Preserve quota percentages, reset times and unknown values as reported. Retain the exact credit text and supply a decimal value only when it is representable without rounding. There is no established fixed weekly token allowance.

Track paid spend and monetary credit in their native currency. Routing must handle stale or missing quota and spending evidence explicitly. A quota observation supplies no authority to spend or redeem a reset grant.
