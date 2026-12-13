(() => {
  const icons = {
    menu: "M4 6h16M4 12h16M4 18h16",
    chat: "M20 11.5a7.5 7.5 0 0 1-7.5 7.5H5l1.5-3A7.5 7.5 0 1 1 20 11.5Z",
    music: "M9 18V5l11-2v13M9 10l11-2M9 18a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0Zm11-2a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0Z",
    layers: "m12 3 9 5-9 5-9-5 9-5Zm-9 9 9 5 9-5m-18 4 9 5 9-5",
    terminal: "m4 7 5 5-5 5m8 0h8",
    link: "m10 13 4-4m-6 7-1 1a3.5 3.5 0 0 1-5-5l4-4a3.5 3.5 0 0 1 5 0m2 8a3.5 3.5 0 0 0 5 0l4-4a3.5 3.5 0 0 0-5-5l-1 1",
    gift: "M4 11h16v10H4zm-1-4h18v4H3zm9 0v14m0-14c-7 0-6-7-2-4l2 4c7 0 6-7 2-4z",
    settings: "M5 5v14m7-14v14m7-14v14M3 9h4m3 6h4m3-7h4",
    previous: "M5 5v14m14-14-10 7 10 7V5Z",
    play: "m8 5 11 7-11 7V5Z",
    pause: "M9 5v14m6-14v14",
    next: "M19 5v14M5 5l10 7-10 7V5Z"
  };
  const svgNamespace = "http://www.w3.org/2000/svg";
  for (const element of document.querySelectorAll("[data-icon]")) {
    const svg = document.createElementNS(svgNamespace, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("class", "ui-icon");
    svg.setAttribute("aria-hidden", "true");
    const path = document.createElementNS(svgNamespace, "path");
    path.setAttribute("d", icons[element.dataset.icon]);
    svg.append(path);
    element.prepend(svg);
  }

  const shell = document.getElementById("app-shell");
  const menuToggle = document.getElementById("toggle-sidebar");
  const menuItems = [...document.querySelectorAll("#module-nav [data-module]")];
  const modulePages = document.getElementById("module-pages");
  const compactPreference = document.getElementById("settings-collapse-sidebar");
  const narrow = window.matchMedia("(max-width: 560px)");
  const storageKey = "chatLive.sidebarCollapsed";
  let savedPreference;
  try {
    const saved = localStorage.getItem(storageKey);
    if (saved === "true" || saved === "false") savedPreference = saved === "true";
  } catch {
    // The sidebar can still be changed for this session.
  }

  function showSidebarState(collapsed) {
    shell.dataset.collapsed = String(collapsed);
    menuToggle.setAttribute("aria-expanded", String(!collapsed));
    menuToggle.title = collapsed ? "Expandir menu" : "Recolher menu";
    menuToggle.setAttribute("aria-label", menuToggle.title);
    compactPreference.checked = collapsed;
  }

  function saveSidebarState(collapsed) {
    savedPreference = collapsed;
    showSidebarState(collapsed);
    try {
      localStorage.setItem(storageKey, String(collapsed));
    } catch {
      // Keep the selected layout for this session.
    }
  }

  showSidebarState(savedPreference ?? narrow.matches);
  narrow.addEventListener("change", () => showSidebarState(savedPreference ?? narrow.matches));
  menuToggle.addEventListener("click", () => saveSidebarState(shell.dataset.collapsed !== "true"));
  compactPreference.addEventListener("change", () => saveSidebarState(compactPreference.checked));

  function showModule(active) {
    modulePages.hidden = active === "chat";
    for (const item of menuItems) {
      const selected = item.dataset.module === active;
      document.getElementById(item.dataset.module + "-page").hidden = !selected;
      if (selected) item.setAttribute("aria-current", "page");
      else item.removeAttribute("aria-current");
    }
  }

  for (const item of menuItems) {
    item.addEventListener("click", () => showModule(item.dataset.module));
  }

  document.getElementById("settings-open-alerts").addEventListener("click", () => {
    document.getElementById("chat-settings").showModal();
  });

  for (const button of modulePages.querySelectorAll("[data-chat-target]")) {
    button.addEventListener("click", () => {
      showModule("chat");
      const target = document.getElementById(button.dataset.chatTarget);
      if (target.tagName === "SUMMARY") target.parentElement.open = true;
      (target.disabled ? document.querySelector('[data-chat-source="twitch"] button') : target).focus();
    });
  }

  for (const platform of ["twitch", "kick"]) {
    const source = document.getElementById(platform + "-status");
    const card = document.getElementById(platform + "-card-status");
    const syncStatus = () => {
      card.textContent = source.textContent;
      card.dataset.state = source.dataset.state;
    };
    syncStatus();
    new MutationObserver(syncStatus).observe(source, { childList: true, attributes: true, attributeFilter: ["data-state"] });
  }

  const loginStatus = document.getElementById("twitch-login-status");
  const logout = document.getElementById("twitch-logout");
  const account = document.getElementById("twitch-card-account");
  function syncTwitchAccount() {
    account.textContent = logout.hidden ? "Nenhuma conta autorizada para resgates." : loginStatus.textContent;
  }
  syncTwitchAccount();
  const loginObserver = new MutationObserver(syncTwitchAccount);
  loginObserver.observe(loginStatus, { childList: true });
  loginObserver.observe(logout, { attributes: true, attributeFilter: ["hidden"] });
})();
