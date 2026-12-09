import { lazy, type ComponentType } from 'react';

type Panels = typeof import('./workflow-panels');

export function deferredPanel<Props>(select: (panels: Panels) => ComponentType<Props>) {
  return lazy(async () => ({ default: select(await import('./workflow-panels')) }));
}
