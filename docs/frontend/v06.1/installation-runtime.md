# Installation runtime samples

The Admin runtime panel and headless `platform runtime` command read the same bounded installation projection. The interactive principal needs both installation runtime and observability grants plus the observability access-token scope. The panel offers manual, 15-second and 60-second refresh independently of the operator's sampling interval.

Process CPU is measured in cores, process resident memory in bytes and each scheduler state in jobs. The chart and accessible table preserve timestamps, measurement units, gaps and recorded zeros. An unavailable sampler and an awaiting-first-sample state have distinct presentations. The read includes up to 60 samples without workspace labels, private tasks, spans or trace identifiers.

The timing table reports completed operations from a fixed vocabulary. Each row shows the sample count, minimum, maximum, sum and nearest-rank p50, p95 and p99 in milliseconds. Groups with fewer than 20 samples are marked. The table can have observations before the first host sample. The existing machine-authorized operations endpoint retains its broader diagnostic surface and raw spans under separate authority.

The integrated directory fixture enables a five-second sampler. A separately authenticated headless CLI and the production browser must observe an identical retained sample. The browser checks its resident bytes against that sample. Following grant withdrawal, the endpoint must deny and the panel must disappear. The individual workflow fixture compares the browser timing table with percentiles independently calculated from the locally retained operation spans after actual Analyze, Assist and Build work. Native PostgreSQL, browser and controlled system performance evidence remains candidate-specific.

The separate machine endpoints `/api/v1/observability/operations` and
`/api/v1/observability/metrics` revalidate the installation’s management
reader, process epoch and telemetry declaration through bounded response
delivery. The operations response uses the deployment-configured incident
workspace and reports a missing alert count as null. Time spent reading
incidents is included when assigning sample freshness. These endpoints
preserve their existing machine credentials and representation. Prometheus
formats one captured sample. Once it expires the endpoint returns an empty
exposition. Historical values retain their observation time and stale label
on the JSON endpoint.
