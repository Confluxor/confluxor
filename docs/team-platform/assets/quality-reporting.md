# AI adoption and outcome reporting

Target for T08. This is an optional read model of existing Orchestrix facts. Charts, the CLI and authorised external consumers use the same definitions. Losing analytics does not interrupt execution or the mandatory owner clarification gate.

![Target reporting architecture](quality-reporting.png)

```mermaid
flowchart TD
    A["Task intake and template revision"] --> E["Versioned reporting signals"]
    B["Execution, pauses and metering"] --> E
    C["Reviews and confirmed outcomes"] --> E
    D["Optional external outcome source"] -.-> E
    E --> F["Deduplicated projection"]
    F --> G["Metrics and coaching rules"]
    G --> H["Scoped reporting API"]
    H --> I["My AI work and CLI"]
    H --> J["Team and executive views"]
    H -.-> K["Optional aggregate export"]
```

Solid edges form the pilot data path; dotted edges are optional adapter contracts exercised offline. A later vendor integration such as Jellyfish is not a pilot dependency. No direct portal-to-vendor traffic, raw ticket export or separate spending ledger. The reporting API enforces current data access even on precomputed statistics. The [dashboard preview](quality-dashboards.png) shows illustrative data only. The canonical specification explains denominators, coverage, attribution and safe drill-down.
