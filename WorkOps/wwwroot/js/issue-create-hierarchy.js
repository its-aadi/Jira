(function () {
  function $(sel, root) { return (root || document).querySelector(sel); }
  function $all(sel, root) { return [].slice.call((root || document).querySelectorAll(sel)); }

  function kindForType(sel, t) {
    if (!t) return null;
    if (t === sel.dataset.epic) return null;
    if (t === sel.dataset.story) return 'epic';
    if (t === sel.dataset.task || t === sel.dataset.bug) return 'story';
    return null;
  }

  function labelForType(sel, t) {
    if (!t) return 'Parent work item';
    if (t === sel.dataset.story) return 'Link to epic';
    if (t === sel.dataset.task || t === sel.dataset.bug) return 'Link to user story';
    return 'Parent work item';
  }

  function setParentOptions(select, items, currentValue) {
    var keep = String(currentValue || '');
    select.innerHTML = '';
    var opt0 = document.createElement('option');
    opt0.value = '';
    opt0.textContent = '— Select one —';
    if (!keep) opt0.selected = true;
    select.appendChild(opt0);
    (items || []).forEach(function (it) {
      var o = document.createElement('option');
      o.value = String(it.id);
      o.textContent = it.label;
      if (it.startDate) o.dataset.startDate = String(it.startDate);
      if (it.endDate) o.dataset.endDate = String(it.endDate);
      if (keep && o.value === keep) o.selected = true;
      select.appendChild(o);
    });
  }

  function enforceDateRange() {
    var parentSel = $('#Input_ParentIssueId');
    var startInput = $('#Input_StartDate');
    var endInput = $('#Input_EndDate');
    if (!parentSel || !startInput || !endInput) return;

    var selected = parentSel.options[parentSel.selectedIndex];
    var parentStart = selected && selected.dataset ? (selected.dataset.startDate || '') : '';
    var parentEnd = selected && selected.dataset ? (selected.dataset.endDate || '') : '';

    if (parentStart) {
      startInput.min = parentStart;
      endInput.min = parentStart;
    } else {
      startInput.removeAttribute('min');
      endInput.removeAttribute('min');
    }

    if (parentEnd) {
      startInput.max = parentEnd;
      endInput.max = parentEnd;
    } else {
      startInput.removeAttribute('max');
      endInput.removeAttribute('max');
    }

    if (startInput.value && startInput.min && startInput.value < startInput.min) {
      startInput.value = startInput.min;
    }
    if (startInput.value && startInput.max && startInput.value > startInput.max) {
      startInput.value = startInput.max;
    }
    if (endInput.value && endInput.min && endInput.value < endInput.min) {
      endInput.value = endInput.min;
    }
    if (endInput.value && endInput.max && endInput.value > endInput.max) {
      endInput.value = endInput.max;
    }

    if (startInput.value) {
      endInput.min = endInput.min ? (endInput.min > startInput.value ? endInput.min : startInput.value) : startInput.value;
      if (endInput.value && endInput.value < startInput.value) {
        endInput.value = startInput.value;
      }
    }
  }

  function refresh() {
    var projectSel = $('#Input_ProjectId');
    var typeSel = $('#Input_IssueType');
    var field = $('#parent-link-field');
    var parentSel = $('#Input_ParentIssueId');
    var label = $('#parent-link-label');
    var hint = $('#parent-link-hint');
    if (!projectSel || !typeSel || !field || !parentSel) return;

    var root = (field.getAttribute('data-api-root') || '/api/projects').replace(/\/$/, '');
    var pid = projectSel.value;
    var t = typeSel.value;
    var kind = kindForType(typeSel, t);
    if (label) label.textContent = labelForType(typeSel, t);

    if (t === (typeSel.dataset.epic)) {
      field.classList.add('d-none');
      parentSel.disabled = true;
      parentSel.value = '';
      if (hint) hint.removeAttribute('hidden');
      enforceDateRange();
      return;
    }

    field.classList.remove('d-none');
    parentSel.disabled = false;
    if (hint) hint.setAttribute('hidden', 'hidden');

    if (!kind || !pid) {
      setParentOptions(parentSel, [], '');
      return;
    }

    var url = root + '/' + encodeURIComponent(pid) + '/link-options?kind=' + encodeURIComponent(kind);
    fetch(url, { credentials: 'same-origin' })
      .then(function (r) { if (!r.ok) throw new Error(); return r.json(); })
      .then(function (data) {
        setParentOptions(parentSel, Array.isArray(data) ? data : [], parentSel.value);
        enforceDateRange();
      })
      .catch(function () {
        setParentOptions(parentSel, [], '');
        enforceDateRange();
      });
  }

  function boot() {
    var typeSel = $('#Input_IssueType');
    var projectSel = $('#Input_ProjectId');
    var parentSel = $('#Input_ParentIssueId');
    var startInput = $('#Input_StartDate');
    var endInput = $('#Input_EndDate');
    if (!typeSel) return;
    if (typeSel) typeSel.addEventListener('change', function () { refresh(); });
    if (projectSel) projectSel.addEventListener('change', function () { refresh(); });
    if (parentSel) parentSel.addEventListener('change', enforceDateRange);
    if (startInput) startInput.addEventListener('change', enforceDateRange);
    if (endInput) endInput.addEventListener('change', enforceDateRange);
    refresh();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
