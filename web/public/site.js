const theme = document.querySelector("[data-theme-picker]");
if (theme) {
  function setTheme(value) {
    if (value === "light" || value === "dark") {
      document.documentElement.dataset.theme = value;
      theme.value = value;
    } else {
      delete document.documentElement.dataset.theme;
      theme.value = "system";
    }
  }
  try {
    setTheme(localStorage.getItem("orchestrix-theme"));
  } catch {
    setTheme("system");
  }
  theme.closest("label").hidden = false;
  theme.addEventListener("change", () => {
    setTheme(theme.value);
    try {
      localStorage.setItem("orchestrix-theme", theme.value);
    } catch {
      // The selection still applies to this page.
    }
  });
}

const guide = document.querySelector(".guide-nav");
if (guide) {
  const narrow = matchMedia("(max-width: 40rem)");
  guide.open = !narrow.matches;
  narrow.addEventListener("change", (event) => {
    guide.open = !event.matches;
  });
}

for (const menu of document.querySelectorAll(".mobile-nav")) {
  menu.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && menu.open) {
      menu.open = false;
      menu.querySelector("summary").focus();
    }
  });
}

for (const button of document.querySelectorAll("[data-copy]")) {
  button.hidden = false;
  button.addEventListener("click", async () => {
    const group = button.closest("figure");
    const code = group.querySelector("code");
    const status = group.querySelector("[role=status]");
    try {
      await navigator.clipboard.writeText(code.textContent);
      status.textContent = "Copied to clipboard.";
    } catch {
      const selection = window.getSelection();
      if (selection) {
        const range = document.createRange();
        range.selectNodeContents(code);
        selection.removeAllRanges();
        selection.addRange(range);
      }
      status.textContent =
        "Use your keyboard or browser menu to copy the code.";
    }
  });
}

for (const group of document.querySelectorAll("[data-install-tabs]")) {
  const list = group.querySelector("[data-tab-list]");
  const tabs = [...list.querySelectorAll("button")];
  const panels = tabs.map((tab) => document.getElementById(tab.dataset.panel));
  list.hidden = false;
  list.setAttribute("role", "tablist");
  for (const [index, tab] of tabs.entries()) {
    tab.setAttribute("role", "tab");
    tab.setAttribute("aria-controls", panels[index].id);
    panels[index].setAttribute("role", "tabpanel");
    panels[index].setAttribute("aria-labelledby", tab.id);
    panels[index].tabIndex = 0;
    tab.addEventListener("click", () => activate(index));
    tab.addEventListener("keydown", (event) => {
      const target = {
        ArrowRight: (index + 1) % tabs.length,
        ArrowLeft: (index - 1 + tabs.length) % tabs.length,
        Home: 0,
        End: tabs.length - 1,
      }[event.key];
      if (target === undefined) return;
      event.preventDefault();
      activate(target);
      tabs[target].focus();
    });
  }
  function activate(selected) {
    for (const [index, tab] of tabs.entries()) {
      const active = selected === index;
      tab.setAttribute("aria-selected", String(active));
      tab.tabIndex = active ? 0 : -1;
      panels[index].hidden = !active;
    }
  }
  activate(0);
}
