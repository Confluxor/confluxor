import { useId, useRef, useState, type ReactNode } from 'react';
import type { Row, Json } from './api';
import { digest, metric, uuid } from './api';
import { t, retranslate, useLanguage } from './i18n';

const protectedField = /^(?:access.?token|bearer|refresh.?token|id.?token|api.?key|secret|private.?key|password|credential.?value|authorization)$/i;
export function label(key: string) {
  return key.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/[_-]/g, ' ').replace(/^./, letter => letter.toUpperCase());
}
export function display(value: unknown): string {
  if (value == null) return 'Unavailable';
  if (typeof value === 'boolean') return value ? 'Yes' : 'No';
  if (typeof value === 'object') return JSON.stringify(value, (key, raw: unknown) => protectedField.test(key) ? '[redacted]' : raw, 2);
  return String(value);
}
export function Identifier({ value }: { value: string }) {
  const [copied, setCopied] = useState('');
  return <span className="identifier"><code>{value}</code><button className="quiet compact" type="button" onClick={() => {
    void navigator.clipboard.writeText(value).then(() => setCopied('Copied'), () => setCopied('Clipboard unavailable'));
  }}>Copy<span className="sr-only"> {value}</span></button>{copied && <span role="status">{copied}</span>}</span>;
}
export function Value({ value }: { value: unknown }) {
  if (typeof value === 'string' && (uuid(value) || digest(value))) return <Identifier value={value} />;
  if (value && typeof value === 'object' || typeof value === 'string' && value.includes('\n')) return <pre>{display(value)}</pre>;
  return <>{display(value)}</>;
}
export function Badge({ value }: { value: unknown }) {
  const tone = /^(ready|active|completed|accepted|qualified|current|passed|settled)$/i.test(display(value)) ? 'good'
    : /^(failed|denied|disabled|escalated|rejected|stale|unavailable|refused)$/i.test(display(value)) ? 'bad' : 'neutral';
  return <span className={'badge ' + tone}><span aria-hidden="true" />{display(value)}</span>;
}
export function Heading({ title, description, actions }: { title: string; description?: string; actions?: ReactNode }) {
  return <header className="page-heading"><div><h1>{title}</h1>{description && <p>{description}</p>}</div>{actions}</header>;
}
export function Panel({ title, children, actions, className = '' }: { title: string; children: ReactNode; actions?: ReactNode; className?: string }) {
  const identifier = useId();
  return <section className={'panel ' + className} aria-labelledby={identifier}><header className="panel-heading"><h2 id={identifier}>{title}</h2>{actions}</header>{children}</section>;
}
export function Refresh({ query, children }: { query: { isFetching: boolean; refetch: () => Promise<unknown> }; children: ReactNode }) {
  return <button type="button" disabled={query.isFetching} onClick={() => void query.refetch()}>{children}</button>;
}
export function Feedback({ error, pending, empty }: { error?: Error | null; pending?: boolean; empty?: string }) {
  const arabic = useLanguage() === 'ar';
  if (error) {
    // Messages without Arabic text stay English, left to right, inside a right-to-left page.
    const message = retranslate(error.message);
    const english = /[\u0600-\u06ff]/.test(message) ? undefined : 'en';
    return <p className="notice error" role="alert" lang={english} dir={english && 'ltr'}>{message}</p>;
  }
  if (pending) return <p className="notice" role="status" lang={arabic ? 'ar' : undefined} dir={arabic ? 'rtl' : undefined}>{t('Loading…')}</p>;
  return empty ? <p className="notice" role="status">{empty}</p> : null;
}
export function Facts({ data, fields }: { data: Row; fields?: string[] }) {
  return <dl className="facts">{(fields ?? Object.keys(data)).filter(key => !protectedField.test(key)).map(key =>
    <div key={key}><dt>{label(key)}</dt><dd><Value value={data[key]} /></dd></div>
  )}</dl>;
}
export type Column = { key: string; title?: string; render?: (row: Row) => ReactNode };
export function Table({ caption, data, columns, actions }: { caption: string; data: Row[]; columns?: Column[]; actions?: (row: Row) => ReactNode }) {
  const visible = columns ?? [...new Set(data.flatMap(row => Object.keys(row)))].filter(key => !protectedField.test(key)).map(key => ({ key } satisfies Column) as Column);
  if (!data.length) return <Feedback empty="No records in the selected scope." />;
  return <div className="table-scroll" tabIndex={0} role="region" aria-label={caption}><table>
    <caption className="sr-only">{caption}</caption><thead><tr>{visible.map(col => <th scope="col" key={col.key}>{col.title ?? label(col.key)}</th>)}{actions && <th scope="col">Actions</th>}</tr></thead>
    <tbody>{data.map((row, index) => <tr key={index}>{visible.map(col => <td key={col.key}>{col.render ? col.render(row) : <Value value={row[col.key]} />}</td>)}{actions && <td>{actions(row)}</td>}</tr>)}</tbody>
  </table></div>;
}
export function Confirm({ label: title, children, action, disabled = false }: { label: string; children: ReactNode; action: () => void; disabled?: boolean }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const heading = useId();
  return <><button type="button" disabled={disabled} ref={trigger} onClick={() => dialog.current?.showModal()}>{title}</button>
    <dialog ref={dialog} aria-labelledby={heading} onClose={() => trigger.current?.focus()}><h2 id={heading}>{title}</h2>{children}<div className="actions">
      <button type="button" autoFocus onClick={() => dialog.current?.close()}>Cancel</button>
      <button type="button" className="primary" onClick={() => { dialog.current?.close(); action(); }}>Confirm</button>
    </div></dialog></>;
}
export type Point = { label: string; value: number | null; state?: string };
export function Series({ title, unit, points }: { title: string; unit: string; points: Point[] }) {
  const [active, setActive] = useState<number | null>(null);
  const values = points.flatMap(point => point.value === null ? [] : [point.value]);
  const minimum = Math.min(0, ...values);
  const maximum = Math.max(0, ...values);
  const y = (value: number) => 146 - (value - minimum) / (maximum - minimum || 1) * 122;
  const x = (index: number) => 24 + 552 * (points.length === 1 ? .5 : index / (points.length - 1));
  const selection = active === null ? undefined : points[active];
  return <Panel title={title} className="series">
    <p className="meta">{unit} · {points.length} observations in view</p>
    {values.length > 0 && <svg className="chart" viewBox="0 0 600 164" aria-hidden="true" onMouseLeave={() => setActive(null)}>
      {[24, 65, 105, 146].map(offset => <line key={offset} x1="24" x2="576" y1={offset} y2={offset} className="gridline" />)}
      {points.map((point, index) => {
        const previous = points[index - 1]?.value;
        return point.value === null ? null : <g key={index}>
          {previous != null && <line x1={x(index - 1)} x2={x(index)} y1={y(previous)} y2={y(point.value)} className="trend" />}
          <circle cx={x(index)} cy={y(point.value)} r="4" className="point" />
          <circle cx={x(index)} cy={y(point.value)} r="10" fill="transparent" onMouseEnter={() => setActive(index)} />
        </g>;
      })}
    </svg>}
    {selection && <p className="meta">{selection.label} · {selection.value} {unit}</p>}
    <details><summary>{title} data and accessible chart alternative</summary>
      <Table caption={title + ' (' + unit + ')'} data={points.map(point => ({ time: point.label, value: point.value, state: point.state ?? (point.value === null ? 'Unavailable' : 'Observed') }))} />
    </details>
  </Panel>;
}
export function MetricCards({ entries }: { entries: { name: string; value: Json | undefined; unit?: string }[] }) {
  return <div className="metric-grid">{entries.map(entry => <div className="metric" key={entry.name}>
    <span>{entry.name}</span><strong>{metric(entry.value) === null ? display(entry.value) : Number(entry.value).toLocaleString(undefined, { maximumFractionDigits: 6 })}</strong>
    {entry.unit && <small>{entry.unit}</small>}
  </div>)}</div>;
}
