(function () {
  function blockKeyboardTyping(event) {
    var allowedControl = event.key === 'Tab' || event.key === 'Shift' || event.key === 'Escape';
    if (allowedControl) {
      return;
    }

    event.preventDefault();
  }

  function blockPaste(event) {
    event.preventDefault();
  }

  function attachCalendarOnlyBehavior(input) {
    if (!input || input.dataset.calendarOnlyBound === '1') {
      return;
    }

    input.dataset.calendarOnlyBound = '1';
    input.setAttribute('autocomplete', 'off');
    input.addEventListener('keydown', blockKeyboardTyping);
    input.addEventListener('paste', blockPaste);
    input.addEventListener('drop', blockPaste);
  }

  function boot() {
    var dateInputs = document.querySelectorAll('input[type="date"].WorkOps-calendar-only');
    Array.prototype.forEach.call(dateInputs, attachCalendarOnlyBehavior);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
