const icons: Record<string, string> = {
  grid: 'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
  pulse: 'M2 12h5l3-8 4 16 3-8h5', layers: 'm12 3 10 5-10 5L2 8zM2 12l10 5 10-5M2 16l10 5 10-5',
  wallet: 'M3 6h17v13H3zM3 6l14-3 1 3M16 11h5v4h-5z',
  shield: 'm12 2 8 4v6c0 5-4 8-8 10-4-2-8-5-8-10V6zM9 12l2 2 4-4',
  bell: 'M5 17h14l-2-3V9a5 5 0 0 0-10 0v5zM10 21h4',
  settings: 'M3 6h18M3 12h18M3 18h18M8 4v4M16 10v4M10 16v4',
  gear: 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM10.3 2h3.4l.5 2.6 1.7.7 2.2-1.5 2.4 2.4-1.5 2.2.7 1.7 2.6.5v3.4l-2.6.5-.7 1.7 1.5 2.2-2.4 2.4-2.2-1.5-1.7.7-.5 2.6h-3.4l-.5-2.6-1.7-.7-2.2 1.5-2.4-2.4 1.5-2.2-.7-1.7-2.6-.5v-3.4l2.6-.5.7-1.7-1.5-2.2 2.4-2.4 2.2 1.5 1.7-.7z',
  copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
  check: 'M4 12l5 5L20 6',
  pencil: 'M4 20l1-4L16 5l3 3L8 19zM14 7l3 3',
  list: 'M8 5h13M8 12h13M8 19h13M3 5h1M3 12h1M3 19h1',
  users: 'M11 7a3 3 0 1 1-6 0 3 3 0 0 1 6 0zM2 20v-2a6 6 0 0 1 12 0v2M17 4a3 3 0 0 1 0 6m1 3a5 5 0 0 1 4 5v2',
  chat: 'M3 4h18v12H9l-6 4zM7 8h10m-10 4h6',
  link: 'm9 15 6-6m-7 9-1 1a4 4 0 0 1-6-6l4-4a4 4 0 0 1 6 0m2 6a4 4 0 0 0 6 0l4-4a4 4 0 0 0-6-6l-1 1',
  sun: 'M12 2v2m0 16v2M2 12h2m16 0h2M5 5l2 2m10 10 2 2m0-14-2 2M7 17l-2 2M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0z',
  mark: 'M12 2 3 7v10l9 5 9-5V7zM3 7l9 5 9-5m-9 5v10m-5-9 5-3 5 3',
};
export function Icon({ name }: { name: string }) {
  return <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.55" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d={icons[name] ?? icons.grid} />
  </svg>;
}
