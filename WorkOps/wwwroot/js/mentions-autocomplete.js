(function () {
  function getCaretCoordinates(textarea, position) {
    var div = document.createElement('div');
    var style = window.getComputedStyle(textarea);
    var properties = [
      'boxSizing', 'width', 'height',
      'overflowX', 'overflowY',
      'borderTopWidth', 'borderRightWidth', 'borderBottomWidth', 'borderLeftWidth',
      'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft',
      'fontStyle', 'fontVariant', 'fontWeight', 'fontStretch', 'fontSize', 'lineHeight', 'fontFamily',
      'textAlign', 'textTransform', 'textIndent', 'textDecoration',
      'letterSpacing', 'wordSpacing', 'tabSize', 'MozTabSize'
    ];

    div.style.position = 'absolute';
    div.style.visibility = 'hidden';
    div.style.whiteSpace = 'pre-wrap';
    div.style.wordWrap = 'break-word';
    div.style.top = '0';
    div.style.left = '-9999px';

    properties.forEach(function (p) { div.style[p] = style[p]; });
    div.textContent = (textarea.value || '').substring(0, position);

    var span = document.createElement('span');
    span.textContent = (textarea.value || '').substring(position) || '.';
    div.appendChild(span);
    document.body.appendChild(div);

    var coordinates = {
      left: span.offsetLeft - textarea.scrollLeft,
      top: span.offsetTop - textarea.scrollTop
    };

    document.body.removeChild(div);
    return coordinates;
  }

  function ensureWrap(textarea) {
    var wrap = textarea.closest('.WorkOps-user-autocomplete-wrap');
    if (!wrap) {
      wrap = document.createElement('div');
      wrap.className = 'WorkOps-user-autocomplete-wrap';
      textarea.parentNode.insertBefore(wrap, textarea);
      wrap.appendChild(textarea);
    }
    return wrap;
  }

  function init(textarea) {
    if (textarea.dataset.mentionsInit === '1') return;
    textarea.dataset.mentionsInit = '1';

    var endpoint = textarea.getAttribute('data-mention-search-endpoint') || '/api/users/mention-search';
    var hiddenId = textarea.getAttribute('data-mentions-hidden-id');
    var hiddenInput = hiddenId ? document.getElementById(hiddenId) : null;
    var minChars = parseInt(textarea.getAttribute('data-mention-min') || '1', 10);
    if (isNaN(minChars) || minChars < 1) {
      minChars = 1;
    }

    var wrap = ensureWrap(textarea);
    var list = document.createElement('ul');
    list.className = 'WorkOps-user-autocomplete-list WorkOps-mentions-autocomplete-list';
    list.setAttribute('role', 'listbox');
    list.setAttribute('hidden', 'hidden');
    wrap.appendChild(list);

    var activeIndex = -1;
    var items = [];
    var selectedMentionsById = {};
    var debounceTimer = null;
    var searchGen = 0;
    var mentionStart = -1;

    function close() {
      list.setAttribute('hidden', 'hidden');
      list.innerHTML = '';
      items = [];
      activeIndex = -1;
      mentionStart = -1;
    }

    function parseMentionQuery() {
      var cursor = textarea.selectionStart;
      var text = textarea.value || '';
      var uptoCursor = text.slice(0, cursor);
      var at = uptoCursor.lastIndexOf('@');
      if (at < 0) return null;

      // Mention must start at text start or after whitespace.
      if (at > 0 && !/\s/.test(uptoCursor.charAt(at - 1))) return null;

      var tail = uptoCursor.slice(at + 1);
      if (!tail || /\s/.test(tail)) return null;

      if (!/^[a-zA-Z0-9._-]+$/.test(tail)) return null;
      return { query: tail, start: at, cursor: cursor };
    }

    function runSearch(queryObj) {
      var g = ++searchGen;
      var url = endpoint + (endpoint.indexOf('?') >= 0 ? '&' : '?') + 'q=' + encodeURIComponent(queryObj.query);
      fetch(url, { credentials: 'same-origin' })
        .then(function (r) { if (!r.ok) throw new Error(); return r.json(); })
        .then(function (data) {
          if (g !== searchGen) return;
          mentionStart = queryObj.start;
          render(Array.isArray(data) ? data : []);
        })
        .catch(function () {
          if (g === searchGen) close();
        });
    }

    function scheduleSearch(queryObj) {
      if (debounceTimer) clearTimeout(debounceTimer);
      debounceTimer = setTimeout(function () {
        debounceTimer = null;
        runSearch(queryObj);
      }, 180);
    }

    function parseIdSet() {
      if (!hiddenInput || !hiddenInput.value) return new Set();
      return new Set(
        hiddenInput.value
          .split(',')
          .map(function (x) { return x.trim(); })
          .filter(function (x) { return /^[0-9]+$/.test(x); })
      );
    }

    function setIdSet(idSet) {
      if (!hiddenInput) return;
      hiddenInput.value = Array.from(idSet).join(',');
    }

    function normalizeRows(rows) {
      return rows
        .map(function (row) {
          if (typeof row === 'string') {
            return null;
          }
          if (!row || typeof row !== 'object') return null;
          if (typeof row.id !== 'number' || !row.label) return null;
          return { id: row.id, label: row.label };
        })
        .filter(function (x) { return x !== null; });
    }

    function render(rows) {
      list.innerHTML = '';
      items = normalizeRows(rows);
      if (!items.length) {
        close();
        return;
      }

      items.forEach(function (item) {
        var li = document.createElement('li');
        li.setAttribute('role', 'option');
        li.textContent = item.label;
        li.addEventListener('mousedown', function (e) {
          e.preventDefault();
          select(item);
        });
        list.appendChild(li);
      });

      positionListNearCaret();
      list.removeAttribute('hidden');
    }

    function positionListNearCaret() {
      var queryObj = parseMentionQuery();
      if (!queryObj) return;

      var caret = getCaretCoordinates(textarea, queryObj.start + 1);
      list.style.left = Math.max(6, caret.left) + 'px';
      list.style.top = (caret.top + 24) + 'px';
    }

    function select(item) {
      if (mentionStart < 0) return;
      var cursor = textarea.selectionStart;
      var text = textarea.value || '';
      var before = text.slice(0, mentionStart);
      var after = text.slice(cursor);
      textarea.value = before + '@' + item.label + ' ' + after;

      var nextCaret = (before + '@' + item.label + ' ').length;
      textarea.setSelectionRange(nextCaret, nextCaret);

      if (item.id && hiddenInput) {
        var idSet = parseIdSet();
        idSet.add(String(item.id));
        selectedMentionsById[String(item.id)] = item.label;
        setIdSet(idSet);
      }

      textarea.dispatchEvent(new Event('input', { bubbles: true }));
      textarea.dispatchEvent(new Event('change', { bubbles: true }));
      close();
      textarea.focus();
    }

    function onInput() {
      activeIndex = -1;
      var queryObj = parseMentionQuery();
      if (!queryObj || queryObj.query.length < minChars) {
        close();
        return;
      }
      scheduleSearch(queryObj);
    }

    textarea.addEventListener('input', onInput);
    textarea.addEventListener('click', onInput);
    textarea.addEventListener('keyup', onInput);
    textarea.addEventListener('scroll', positionListNearCaret);
    textarea.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') {
        close();
        return;
      }

      if (list.hasAttribute('hidden') || !items.length) return;
      var li = list.querySelectorAll('li');

      if (e.key === 'ArrowDown') {
        e.preventDefault();
        activeIndex = Math.min(activeIndex + 1, li.length - 1);
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        activeIndex = Math.max(activeIndex - 1, 0);
      } else if (e.key === 'Enter' && activeIndex >= 0) {
        e.preventDefault();
        if (items[activeIndex]) {
          select(items[activeIndex]);
        }
        return;
      } else if (e.key === 'Enter' && items.length > 0) {
        // When suggestions are visible but nothing is arrow-selected yet,
        // treat Enter as selecting the first suggestion instead of form submit.
        e.preventDefault();
        select(items[0]);
        return;
      } else {
        return;
      }

      for (var i = 0; i < li.length; i++) {
        li[i].classList.toggle('WorkOps-user-autocomplete-item-active', i === activeIndex);
      }
    });

    document.addEventListener('click', function (ev) {
      if (!wrap.contains(ev.target)) {
        close();
      }
    });
  }

  function boot() {
    document.querySelectorAll('textarea.WorkOps-mentions-autocomplete').forEach(init);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
