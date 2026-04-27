(function () {
  function positionDropdown(input, el) {
    var r = input.getBoundingClientRect();
    el.style.minWidth = r.width + 'px';
  }

  function init(input) {
    if (input.dataset.userAutocompleteInit === '1') return;
    input.dataset.userAutocompleteInit = '1';
    var minChars = parseInt(input.getAttribute('data-user-search-min') || '2', 10);
    if (isNaN(minChars) || minChars < 1) {
      minChars = 2;
    }
    var endpoint = input.getAttribute('data-user-search-endpoint') || '/api/users/search';
    var wrap = input.closest('.WorkOps-user-autocomplete-wrap');
    if (!wrap) {
      wrap = document.createElement('div');
      wrap.className = 'WorkOps-user-autocomplete-wrap';
      input.parentNode.insertBefore(wrap, input);
      wrap.appendChild(input);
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
      close();
      /* Do not dispatch "input" — it would re-run the search and show the list again */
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

    function onUserTyping() {
      var q = (input.value || '').trim();
      activeIndex = -1;
      if (q.length < minChars) {
        close();
        return;
      }
      scheduleSearch();
    }

    input.addEventListener('input', onUserTyping);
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
    document.addEventListener('click', function (ev) {
      if (!wrap.contains(ev.target)) {
        close();
        cancelPendingSearch();
      }
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', function () {
      document.querySelectorAll('input.WorkOps-user-autocomplete').forEach(init);
    });
  } else {
    document.querySelectorAll('input.WorkOps-user-autocomplete').forEach(init);
  }
})();
