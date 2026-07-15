(function () {
  function positionDropdown(input, el) {
    var r = input.getBoundingClientRect();
    el.style.minWidth = r.width + 'px';
  }

  function resolveEndpoint(input) {
    var endpoint = input.getAttribute('data-user-search-endpoint') || '/api/users/search';
    var projectFieldId = input.getAttribute('data-user-search-project-field');
    if (endpoint.indexOf('{projectId}') < 0 || !projectFieldId) {
      return endpoint;
    }
    var projectField = document.getElementById(projectFieldId);
    var projectId = projectField ? (projectField.value || '').trim() : '';
    if (!projectId) {
      return null;
    }
    return endpoint.replace('{projectId}', encodeURIComponent(projectId));
  }

  function init(input) {
    if (input.dataset.userAutocompleteInit === '1') return;
    input.dataset.userAutocompleteInit = '1';

    var minChars = parseInt(input.getAttribute('data-user-search-min') || '2', 10);
    if (isNaN(minChars) || minChars < 0) {
      minChars = 2;
    }
    var requireSelection = input.getAttribute('data-user-search-require-selection') === 'true';

    var wrap = input.closest('.WorkOps-user-autocomplete-wrap');
    if (!wrap) {
      wrap = document.createElement('div');
      wrap.className = 'WorkOps-user-autocomplete-wrap';
      input.parentNode.insertBefore(wrap, input);
      wrap.appendChild(input);
    }

    var hint = wrap.querySelector('.WorkOps-user-autocomplete-hint');
    if (!hint && requireSelection) {
      hint = document.createElement('p');
      hint.className = 'WorkOps-user-autocomplete-hint page-muted small mb-0 mt-1';
      hint.textContent = 'Type to search, then pick a name from the list.';
      wrap.appendChild(hint);
    }

    var list = document.createElement('ul');
    list.className = 'WorkOps-user-autocomplete-list';
    list.setAttribute('role', 'listbox');
    list.setAttribute('hidden', 'hidden');
    list.id = 'uac-list-' + Math.random().toString(36).slice(2, 9);
    input.setAttribute('role', 'combobox');
    input.setAttribute('aria-autocomplete', 'list');
    input.setAttribute('aria-expanded', 'false');
    input.setAttribute('aria-controls', list.id);
    wrap.appendChild(list);

    var activeIndex = -1;
    var items = [];
    var searchDebounceTimer = null;
    var searchGen = 0;
    var lastValidValue = requireSelection ? (input.value || '').trim() : null;
    var pickedFromList = !!lastValidValue;

    function setInvalid(message) {
      if (!requireSelection) return;
      input.classList.add('is-invalid');
      input.setCustomValidity(message || '');
    }

    function clearInvalid() {
      input.classList.remove('is-invalid');
      input.setCustomValidity('');
    }

    function close() {
      list.setAttribute('hidden', 'hidden');
      list.innerHTML = '';
      items = [];
      activeIndex = -1;
      input.setAttribute('aria-expanded', 'false');
    }

    function cancelPendingSearch() {
      if (searchDebounceTimer) {
        clearTimeout(searchDebounceTimer);
        searchDebounceTimer = null;
      }
    }

    function runSearch() {
      var q = (input.value || '').trim();
      if (q.length < minChars) {
        close();
        return;
      }

      var endpoint = resolveEndpoint(input);
      if (!endpoint) {
        close();
        return;
      }

      var g = ++searchGen;
      var url = endpoint + (endpoint.indexOf('?') >= 0 ? '&' : '?') + 'q=' + encodeURIComponent(q);
      fetch(url, { credentials: 'same-origin' })
        .then(function (r) { if (!r.ok) throw new Error(); return r.json(); })
        .then(function (data) {
          if (g !== searchGen) return;
          render(Array.isArray(data) ? data : []);
        })
        .catch(function () { if (g === searchGen) { close(); } });
    }

    function scheduleSearch() {
      cancelPendingSearch();
      searchDebounceTimer = setTimeout(function () {
        searchDebounceTimer = null;
        runSearch();
      }, 200);
    }

    function select(name) {
      searchGen += 1;
      cancelPendingSearch();
      input.value = name;
      lastValidValue = name;
      pickedFromList = true;
      clearInvalid();
      close();
      input.dispatchEvent(new Event('change', { bubbles: true }));
    }

    function render(rows) {
      list.innerHTML = '';
      items = rows;
      if (!rows.length) {
        list.setAttribute('hidden', 'hidden');
        return;
      }
      rows.forEach(function (name) {
        var li = document.createElement('li');
        li.setAttribute('role', 'option');
        li.textContent = name;
        li.addEventListener('mousedown', function (e) { e.preventDefault(); select(name); });
        list.appendChild(li);
      });
      list.removeAttribute('hidden');
      input.setAttribute('aria-expanded', 'true');
      positionDropdown(input, list);
    }

    function validateSelection() {
      if (!requireSelection) return true;
      var current = (input.value || '').trim();
      if (!current) {
        setInvalid('Select a user from the suggestions.');
        return false;
      }
      if (pickedFromList && lastValidValue && current.toLowerCase() === lastValidValue.toLowerCase()) {
        clearInvalid();
        return true;
      }
      var exact = items.some(function (n) {
        return n.toLowerCase() === current.toLowerCase();
      });
      if (exact) {
        lastValidValue = current;
        pickedFromList = true;
        clearInvalid();
        return true;
      }
      setInvalid('No matching user. Choose a name from the suggestions.');
      return false;
    }

    function onUserTyping() {
      var q = (input.value || '').trim();
      activeIndex = -1;
      pickedFromList = false;
      if (requireSelection) {
        clearInvalid();
      }
      if (q.length < minChars) {
        close();
        return;
      }
      scheduleSearch();
    }

    input.addEventListener('input', onUserTyping);
    input.addEventListener('blur', function () {
      if (requireSelection) {
        validateSelection();
      }
    });
    input.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') {
        cancelPendingSearch();
        close();
        return;
      }
      if (!list.hasAttribute('hidden') && items.length) {
        var li = list.querySelectorAll('li');
        if (e.key === 'ArrowDown') {
          e.preventDefault();
          activeIndex = Math.min(activeIndex + 1, li.length - 1);
          li[activeIndex].classList.add('WorkOps-user-autocomplete-item-active');
          for (var j = 0; j < li.length; j++) { if (j !== activeIndex) li[j].classList.remove('WorkOps-user-autocomplete-item-active'); }
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          activeIndex = Math.max(activeIndex - 1, 0);
          if (li[activeIndex]) li[activeIndex].classList.add('WorkOps-user-autocomplete-item-active');
          for (var k = 0; k < li.length; k++) { if (k !== activeIndex) li[k].classList.remove('WorkOps-user-autocomplete-item-active'); }
        } else if (e.key === 'Enter' && activeIndex >= 0) {
          e.preventDefault();
          if (li[activeIndex]) select(li[activeIndex].textContent);
        }
      }
    });

    var form = input.closest('form');
    if (form && requireSelection) {
      form.addEventListener('submit', function (e) {
        if (!validateSelection()) {
          e.preventDefault();
          input.reportValidity();
          input.focus();
        }
      });
    }

    var projectFieldId = input.getAttribute('data-user-search-project-field');
    if (projectFieldId) {
      var projectField = document.getElementById(projectFieldId);
      if (projectField) {
        projectField.addEventListener('change', function () {
          input.value = '';
          lastValidValue = '';
          pickedFromList = false;
          clearInvalid();
          close();
        });
      }
    }

    document.addEventListener('click', function (ev) {
      if (!wrap.contains(ev.target)) {
        close();
        cancelPendingSearch();
      }
    });
  }

  function boot() {
    document.querySelectorAll('input.WorkOps-user-autocomplete').forEach(init);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
