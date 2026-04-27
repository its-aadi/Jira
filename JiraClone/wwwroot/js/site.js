// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

(function () {
  const body = document.body;
  const toggle = document.querySelector(".sidebar-open-toggle");
  const backdrop = document.querySelector(".sidebar-backdrop");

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
})();
