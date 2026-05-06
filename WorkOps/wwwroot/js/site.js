// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

(function () {
  const body = document.body;
  const toggle = document.querySelector(".sidebar-open-toggle");
  const backdrop = document.querySelector(".sidebar-backdrop");
  const globalLoader = document.getElementById("globalPageLoader");
  let navigationShouldShowLoader = false;

  function setSidebarOpen(open) {
    body.classList.toggle("layout-sidebar-open", open);
    toggle?.setAttribute("aria-expanded", open ? "true" : "false");
    backdrop?.setAttribute("aria-hidden", open ? "false" : "true");
  }

  toggle?.addEventListener("click", function () {
    setSidebarOpen(!body.classList.contains("layout-sidebar-open"));
  });

  backdrop?.addEventListener("click", function () {
    setSidebarOpen(false);
  });

  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape") {
      setSidebarOpen(false);
    }
  });

  function showGlobalLoader() {
    if (!globalLoader) {
      return;
    }

    globalLoader.classList.add("is-active");
    globalLoader.setAttribute("aria-hidden", "false");
  }

  function hideGlobalLoader() {
    if (!globalLoader) {
      return;
    }

    globalLoader.classList.remove("is-active");
    globalLoader.setAttribute("aria-hidden", "true");
  }

  function isModifiedClick(event) {
    return event.metaKey || event.ctrlKey || event.shiftKey || event.altKey || event.button !== 0;
  }

  function isDownloadLikeNavigation(url) {
    const handler = (url.searchParams.get("handler") || "").toLowerCase();
    const format = (url.searchParams.get("format") || "").toLowerCase();
    const pathname = url.pathname.toLowerCase();

    if (handler === "export" || handler === "attachment") {
      return true;
    }

    if (format === "xlsx" || format === "xls" || format === "csv" || format === "pdf") {
      return true;
    }

    if (pathname.endsWith(".xlsx") || pathname.endsWith(".xls") || pathname.endsWith(".csv") || pathname.endsWith(".pdf")) {
      return true;
    }

    return false;
  }

  document.addEventListener("click", function (event) {
    if (isModifiedClick(event)) {
      return;
    }

    const anchor = event.target.closest("a[href]");
    if (!anchor) {
      return;
    }

    const href = anchor.getAttribute("href");
    if (!href || href.startsWith("#") || href.startsWith("javascript:")) {
      return;
    }

    if (anchor.hasAttribute("download") || (anchor.target && anchor.target !== "_self")) {
      return;
    }

    const destination = new URL(anchor.href, window.location.origin);
    if (destination.origin !== window.location.origin) {
      return;
    }

    if (destination.href === window.location.href) {
      return;
    }

    if (isDownloadLikeNavigation(destination)) {
      return;
    }

    navigationShouldShowLoader = true;
    showGlobalLoader();
  });

  document.addEventListener("submit", function (event) {
    const form = event.target;
    if (!(form instanceof HTMLFormElement)) {
      return;
    }

    const method = (form.method || "get").toLowerCase();
    if (method === "dialog") {
      return;
    }

    const formAction = new URL(form.action || window.location.href, window.location.origin);
    if (isDownloadLikeNavigation(formAction)) {
      return;
    }

    navigationShouldShowLoader = true;
    showGlobalLoader();
  });

  window.addEventListener("pageshow", function () {
    navigationShouldShowLoader = false;
    hideGlobalLoader();
  });

  window.addEventListener("beforeunload", function () {
    if (!navigationShouldShowLoader) {
      return;
    }

    showGlobalLoader();
  });
})();
