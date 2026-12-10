export function downloadGovernancePage(filename: string, page: object) {
  const url = URL.createObjectURL(new Blob([JSON.stringify(page) + '\n'], { type:'application/json' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  link.click();
  // Give the browser time to hand the selected download off before releasing its URL.
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
