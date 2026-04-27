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
      if (keep && o.value === keep) o.selected = true;
      select.appendChild(o);
    });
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
      .then(function (data) { setParentOptions(parentSel, Array.isArray(data) ? data : [], parentSel.value); })
      .catch(function () { setParentOptions(parentSel, [], ''); });
  }

  function boot() {
    var typeSel = $('#Input_IssueType');
    var projectSel = $('#Input_ProjectId');
    if (!typeSel) return;
    if (typeSel) typeSel.addEventListener('change', function () { refresh(); });
    if (projectSel) projectSel.addEventListener('change', function () { refresh(); });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
