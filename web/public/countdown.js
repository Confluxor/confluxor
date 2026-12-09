// The timer only updates its own display. Publication is decided at build time.
export function remaining(milliseconds) {
  const seconds = Math.max(0, Math.ceil(milliseconds / 1000));
  return [
    Math.floor(seconds / 86400),
    Math.floor((seconds % 86400) / 3600),
    Math.floor((seconds % 3600) / 60),
    seconds % 60,
  ];
}

export function mount(timer) {
  const document = timer.ownerDocument;
  const target = Date.parse(timer.dataset.target);
  if (!Number.isFinite(target)) return;
  const digits = timer.querySelector("[data-digits]");
  const fields = digits.querySelectorAll("[data-unit]");
  const toggle = timer.querySelector("button");
  const pending = timer.querySelector("[data-pending]");
  let wake;
  let shown = true;
  function tick() {
    clearTimeout(wake);
    const left = target - Date.now();
    const parts = remaining(left);
    fields.forEach((field, i) => {
      const value = String(parts[i]).padStart(2, "0");
      if (field.textContent !== value) field.textContent = value;
    });
    pending.hidden = left > 0;
    digits.hidden = !shown;
    if (left > 0 && !document.hidden && shown) {
      wake = setTimeout(tick, left % 1000 || 1000);
    } else if (left > 0 && !document.hidden) {
      // A hidden timer still needs to switch to the approval message at expiry.
      wake = setTimeout(tick, Math.min(left, 2147483647));
    }
  }
  timer.dataset.ready = "";
  toggle.hidden = false;
  toggle.addEventListener("click", () => {
    shown = !shown;
    toggle.textContent = shown ? "Hide timer" : "Show timer";
    toggle.setAttribute("aria-expanded", String(shown));
    tick();
  });
  document.addEventListener("visibilitychange", tick);
  document.defaultView.addEventListener("pageshow", tick);
  tick();
}

if (typeof document !== "undefined") {
  document.querySelectorAll("[data-countdown]").forEach(mount);
}
