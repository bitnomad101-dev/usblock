(function () {
  "use strict";

  var KEY = "usblock-theme";
  var root = document.documentElement;

  function currentTheme() {
    return root.getAttribute("data-theme") === "dark" ? "dark" : "light";
  }

  function nextLabel(theme) {
    return theme === "dark" ? "Claro" : "Oscuro";
  }

  function nextAria(theme) {
    return theme === "dark" ? "Activar tema claro" : "Activar tema oscuro";
  }

  function syncButtons() {
    var theme = currentTheme();
    var label = nextLabel(theme);
    var aria = nextAria(theme);
    var labels = document.querySelectorAll("[data-theme-toggle-label]");
    var buttons = document.querySelectorAll("[data-theme-toggle]");

    Array.prototype.forEach.call(labels, function (el) {
      el.textContent = label;
    });
    Array.prototype.forEach.call(buttons, function (btn) {
      btn.setAttribute("aria-label", aria);
      btn.setAttribute("title", aria);
    });
  }

  function applyTheme(theme, persist) {
    root.setAttribute("data-theme", theme);
    if (persist) {
      try {
        localStorage.setItem(KEY, theme);
      } catch (e) {
        /* almacenamiento no disponible: el tema sigue aplicando en la sesión */
      }
    }
    syncButtons();
  }

  function init() {
    syncButtons();
    var buttons = document.querySelectorAll("[data-theme-toggle]");
    Array.prototype.forEach.call(buttons, function (btn) {
      btn.addEventListener("click", function () {
        applyTheme(currentTheme() === "dark" ? "light" : "dark", true);
      });
    });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
