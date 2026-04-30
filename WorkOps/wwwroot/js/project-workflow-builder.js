(function () {
  const root = document.getElementById("WorkflowBuilderRoot");
  const workflowInput = document.getElementById("WorkflowJsonInput");
  const graphCanvas = document.getElementById("WorkflowGraphCanvas");
  if (!root || !workflowInput || !graphCanvas) return;

  const selectionEmpty = document.getElementById("WorkflowSelectionEmpty");

  const statusEditor = document.getElementById("WorkflowStatusEditor");
  const statusLabelInput = document.getElementById("StatusLabelInput");
  const statusCategorySelect = document.getElementById("StatusCategorySelect");

  const transitionEditor = document.getElementById("WorkflowTransitionEditor");
  const transitionNameInput = document.getElementById("TransitionNameInput");
  const transitionRuleInput = document.getElementById("TransitionRuleInput");
  const rulesList = document.getElementById("WorkflowRulesList");

  const NODE_W = 172;
  const NODE_H = 56;
  const SURFACE_MIN_W = 1100;
  const SURFACE_MIN_H = 560;
  const SNAP = 10;

  const defaultState = {
    statuses: [
      { key: "Backlog", label: "To do", category: "todo", x: 120, y: 160 },
      { key: "InProgress", label: "In progress", category: "in-progress", x: 380, y: 160 },
      { key: "InReview", label: "In review", category: "in-progress", x: 640, y: 160 },
      { key: "Done", label: "Done", category: "done", x: 900, y: 160 }
    ],
    transitions: [
      { id: "backlog-inprogress", name: "Start work", fromStatusKey: "Backlog", toStatusKey: "InProgress", rulesSummary: "" },
      { id: "inprogress-inreview", name: "Send for review", fromStatusKey: "InProgress", toStatusKey: "InReview", rulesSummary: "" },
      { id: "inreview-done", name: "Approve", fromStatusKey: "InReview", toStatusKey: "Done", rulesSummary: "" }
    ]
  };

  let state = normalizeState(readInitialState());
  let selection = { type: null, id: null }; // type: "status" | "transition"
  let connectMode = null; // { step: "from"|"to", fromKey: string|null }

  const surface = document.createElement("div");
  surface.className = "workflow-graph-surface";

  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.classList.add("workflow-graph-svg");
  svg.setAttribute("aria-hidden", "true");
  svg.innerHTML = `
    <defs>
      <marker id="workflowArrow" markerWidth="12" markerHeight="12" refX="10" refY="6" orient="auto">
        <path d="M0,0 L12,6 L0,12 Z" class="workflow-edge-arrow"></path>
      </marker>
    </defs>
    <g data-edges></g>
  `;

  const nodesLayer = document.createElement("div");
  nodesLayer.className = "workflow-graph-nodes";

  const hint = document.createElement("div");
  hint.className = "workflow-graph-hint";
  hint.hidden = true;

  surface.appendChild(svg);
  surface.appendChild(nodesLayer);
  surface.appendChild(hint);
  graphCanvas.innerHTML = "";
  graphCanvas.appendChild(surface);

  surface.addEventListener("click", () => {
    if (connectMode) return;
    selection = { type: null, id: null };
    renderSelectionPanel();
    renderNodesOnly();
    renderEdgesOnly();
  });

  bindToolbarActions();
  bindEditorActions();
  bindGlobalKeys();

  renderAll();

  function readInitialState() {
    try {
      const parsed = JSON.parse(root.dataset.initial || "{}");
      if (!Array.isArray(parsed.statuses) || !Array.isArray(parsed.transitions)) {
        return structuredClone(defaultState);
      }
      return parsed;
    } catch {
      return structuredClone(defaultState);
    }
  }

  function normalizeState(raw) {
    const next = {
      statuses: Array.isArray(raw.statuses) ? raw.statuses.map((s, idx) => ({
        key: String(s.key || "").trim() || `Custom${idx + 1}`,
        label: String(s.label || "").trim() || String(s.key || "").trim() || `Custom ${idx + 1}`,
        category: normalizeCategory(s.category),
        x: normalizePos(s.x, 120 + idx * 240),
        y: normalizePos(s.y, 180 + Math.floor(idx / 4) * 180)
      })) : structuredClone(defaultState.statuses),
      transitions: Array.isArray(raw.transitions) ? raw.transitions.map((t) => ({
        id: String(t.id || "").trim() || `t-${Date.now()}`,
        name: String(t.name || "").trim() || "Transition",
        fromStatusKey: String(t.fromStatusKey || "").trim(),
        toStatusKey: String(t.toStatusKey || "").trim(),
        rulesSummary: typeof t.rulesSummary === "string" ? t.rulesSummary : ""
      })) : structuredClone(defaultState.transitions)
    };

    // De-dupe statuses by key (case-insensitive).
    const seen = new Set();
    next.statuses = next.statuses.filter((s) => {
      const k = s.key.toLowerCase();
      if (seen.has(k)) return false;
      seen.add(k);
      return true;
    }).slice(0, 20);

    // Remove invalid transitions.
    const keySet = new Set(next.statuses.map((s) => s.key.toLowerCase()));
    const ids = new Set();
    next.transitions = next.transitions.filter((t) => {
      if (!t.id || ids.has(t.id.toLowerCase())) return false;
      if (!t.fromStatusKey || !t.toStatusKey) return false;
      if (!keySet.has(t.fromStatusKey.toLowerCase())) return false;
      if (!keySet.has(t.toStatusKey.toLowerCase())) return false;
      ids.add(t.id.toLowerCase());
      return true;
    }).slice(0, 50);

    return next;
  }

  function normalizeCategory(value) {
    const token = String(value || "").trim().toLowerCase();
    if (token === "todo" || token === "in-progress" || token === "done") return token;
    return "todo";
  }

  function normalizePos(value, fallback) {
    const num = Number(value);
    if (!Number.isFinite(num) || num < 0 || num > 6000) return fallback;
    return Math.round(num);
  }

  function bindToolbarActions() {
    root.closest("form")?.addEventListener("click", (event) => {
      const button = event.target.closest("[data-workflow-action]");
      if (!button) return;

      const action = button.getAttribute("data-workflow-action");
      if (action === "add-status") {
        addStatus();
      } else if (action === "add-transition") {
        toggleConnectMode();
      } else if (action === "reset-default") {
        state = structuredClone(defaultState);
        state = normalizeState(state);
        selection = { type: null, id: null };
        connectMode = null;
        renderAll();
      } else if (action === "discard") {
        window.location.reload();
      } else if (action === "delete-transition") {
        deleteSelectedTransition();
      } else if (action === "delete-status") {
        deleteSelectedStatus();
      }
    });
  }

  function bindEditorActions() {
    statusLabelInput?.addEventListener("input", () => {
      const status = getSelectedStatus();
      if (!status) return;
      status.label = statusLabelInput.value.trimStart();
      syncToInput();
      renderNodesOnly();
    });

    statusCategorySelect?.addEventListener("change", () => {
      const status = getSelectedStatus();
      if (!status) return;
      status.category = normalizeCategory(statusCategorySelect.value);
      syncToInput();
      renderNodesOnly();
    });

    transitionNameInput?.addEventListener("input", () => {
      const transition = getSelectedTransition();
      if (!transition) return;
      transition.name = transitionNameInput.value.trimStart();
      syncToInput();
      renderEdgesOnly();
    });

    transitionRuleInput?.addEventListener("input", () => {
      const transition = getSelectedTransition();
      if (!transition) return;
      transition.rulesSummary = transitionRuleInput.value;
      syncToInput();
      renderSelectionPanel();
    });
  }

  function bindGlobalKeys() {
    window.addEventListener("keydown", (event) => {
      if (event.key === "Escape" && connectMode) {
        connectMode = null;
        renderHint();
      }
    });
  }

  function toggleConnectMode() {
    if (connectMode) {
      connectMode = null;
      renderHint();
      return;
    }

    connectMode = { step: "from", fromKey: null };
    selection = { type: null, id: null };
    renderSelectionPanel();
    renderHint();
  }

  function renderHint() {
    if (!hint) return;
    if (!connectMode) {
      hint.hidden = true;
      hint.textContent = "";
      return;
    }

    hint.hidden = false;
    hint.textContent =
      connectMode.step === "from"
        ? "Create transition: click the FROM status"
        : "Create transition: click the TO status";
  }

  function addStatus() {
    const index = state.statuses.length + 1;
    const key = uniqueStatusKey(`Custom${index}`);
    const label = `Custom ${index}`;
    const pos = defaultNewStatusPos();
    state.statuses.push({
      key,
      label,
      category: "todo",
      x: pos.x,
      y: pos.y
    });
    selection = { type: "status", id: key };
    syncToInput();
    renderAll();
  }

  function uniqueStatusKey(base) {
    const existing = new Set(state.statuses.map((s) => s.key.toLowerCase()));
    let next = base;
    let counter = 2;
    while (existing.has(next.toLowerCase())) {
      next = `${base}${counter++}`;
    }
    return next;
  }

  function defaultNewStatusPos() {
    const maxX = Math.max(0, ...state.statuses.map((s) => s.x || 0));
    const maxY = Math.max(0, ...state.statuses.map((s) => s.y || 0));
    return {
      x: snap(maxX + 220),
      y: snap(maxY + 0)
    };
  }

  function snap(value) {
    return Math.round(value / SNAP) * SNAP;
  }

  function deleteSelectedTransition() {
    if (selection.type !== "transition" || !selection.id) return;
    state.transitions = state.transitions.filter((t) => t.id !== selection.id);
    selection = { type: null, id: null };
    syncToInput();
    renderAll();
  }

  function deleteSelectedStatus() {
    const status = getSelectedStatus();
    if (!status) return;
    if (state.statuses.length <= 2) return;

    const key = status.key;
    state.statuses = state.statuses.filter((s) => s.key !== key);
    state.transitions = state.transitions.filter((t) => t.fromStatusKey !== key && t.toStatusKey !== key);
    selection = { type: null, id: null };
    connectMode = null;
    syncToInput();
    renderAll();
  }

  function getSelectedStatus() {
    if (selection.type !== "status" || !selection.id) return null;
    return state.statuses.find((s) => s.key === selection.id) || null;
  }

  function getSelectedTransition() {
    if (selection.type !== "transition" || !selection.id) return null;
    return state.transitions.find((t) => t.id === selection.id) || null;
  }

  function renderAll() {
    renderSurfaceSize();
    renderEdgesOnly();
    renderNodesOnly();
    renderSelectionPanel();
    renderHint();
    syncToInput();
  }

  function renderSurfaceSize() {
    const maxX = Math.max(0, ...state.statuses.map((s) => (s.x || 0) + NODE_W + 120));
    const maxY = Math.max(0, ...state.statuses.map((s) => (s.y || 0) + NODE_H + 160));
    const w = Math.max(SURFACE_MIN_W, maxX);
    const h = Math.max(SURFACE_MIN_H, maxY);
    surface.style.width = `${w}px`;
    surface.style.height = `${h}px`;
    svg.setAttribute("width", String(w));
    svg.setAttribute("height", String(h));
  }

  function renderNodesOnly() {
    nodesLayer.innerHTML = "";

    state.statuses.forEach((status) => {
      const node = document.createElement("div");
      node.className = `workflow-node workflow-node--${escapeCss(status.category || "todo")}${selection.type === "status" && selection.id === status.key ? " active" : ""}`;
      node.style.left = `${status.x}px`;
      node.style.top = `${status.y}px`;
      node.setAttribute("data-status-key", status.key);
      node.innerHTML = `
        <div class="workflow-node-label">${escapeHtml(status.label)}</div>
        <div class="workflow-node-key WorkOps-mono">${escapeHtml(status.key)}</div>
      `;

      node.addEventListener("click", (event) => {
        event.stopPropagation();
        handleStatusClick(status.key);
      });

      node.addEventListener("pointerdown", (event) => {
        if (event.button !== 0) return;
        startDragStatus(event, status.key);
      });

      nodesLayer.appendChild(node);
    });
  }

  function handleStatusClick(statusKey) {
    if (connectMode) {
      if (connectMode.step === "from") {
        connectMode.fromKey = statusKey;
        connectMode.step = "to";
        renderHint();
        return;
      }

      if (connectMode.fromKey && connectMode.fromKey !== statusKey) {
        const id = `t-${Date.now()}`;
        state.transitions.push({
          id,
          name: "New transition",
          fromStatusKey: connectMode.fromKey,
          toStatusKey: statusKey,
          rulesSummary: ""
        });
        selection = { type: "transition", id };
      }

      connectMode = null;
      syncToInput();
      renderAll();
      return;
    }

    selection = { type: "status", id: statusKey };
    renderSelectionPanel();
    renderNodesOnly();
    renderEdgesOnly();
  }

  function startDragStatus(event, statusKey) {
    const status = state.statuses.find((s) => s.key === statusKey);
    if (!status) return;

    // If we're connecting transitions, allow click selection but skip dragging.
    if (connectMode) return;

    event.preventDefault();

    selection = { type: "status", id: statusKey };
    renderSelectionPanel();
    renderNodesOnly();
    renderEdgesOnly();

    const surfaceRect = surface.getBoundingClientRect();
    const startX = (event.clientX - surfaceRect.left) + graphCanvas.scrollLeft;
    const startY = (event.clientY - surfaceRect.top) + graphCanvas.scrollTop;
    const offsetX = startX - status.x;
    const offsetY = startY - status.y;

    const move = (moveEvent) => {
      const rect = surface.getBoundingClientRect();
      const x = (moveEvent.clientX - rect.left) + graphCanvas.scrollLeft - offsetX;
      const y = (moveEvent.clientY - rect.top) + graphCanvas.scrollTop - offsetY;
      status.x = snap(Math.max(10, x));
      status.y = snap(Math.max(10, y));
      renderSurfaceSize();
      updateSingleNodePosition(statusKey);
      renderEdgesOnly();
      syncToInput();
    };

    const up = () => {
      window.removeEventListener("pointermove", move);
      window.removeEventListener("pointerup", up);
    };

    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up, { once: true });
  }

  function updateSingleNodePosition(statusKey) {
    const status = state.statuses.find((s) => s.key === statusKey);
    const node = nodesLayer.querySelector(`[data-status-key="${cssEscape(statusKey)}"]`);
    if (!status || !node) return;
    node.style.left = `${status.x}px`;
    node.style.top = `${status.y}px`;
  }

  function renderEdgesOnly() {
    const edgesGroup = svg.querySelector("[data-edges]");
    if (!edgesGroup) return;
    edgesGroup.innerHTML = "";

    state.transitions.forEach((t, index) => {
      const from = getStatusByKey(t.fromStatusKey);
      const to = getStatusByKey(t.toStatusKey);
      if (!from || !to) return;

      const start = anchorRight(from);
      const end = anchorLeft(to);
      const d = bezier(start.x, start.y, end.x, end.y);
      const pathId = `wfedge-${index}-${String(t.id || "").replace(/[^a-zA-Z0-9_-]/g, "")}`;

      const hit = document.createElementNS("http://www.w3.org/2000/svg", "path");
      hit.setAttribute("d", d);
      hit.classList.add("workflow-edge-hit");
      hit.addEventListener("click", (event) => {
        event.stopPropagation();
        selection = { type: "transition", id: t.id };
        renderSelectionPanel();
        renderNodesOnly();
        renderEdgesOnly();
      });

      const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
      path.setAttribute("d", d);
      path.setAttribute("id", pathId);
      path.classList.add("workflow-edge");
      if (selection.type === "transition" && selection.id === t.id) {
        path.classList.add("active");
      }
      path.setAttribute("marker-end", "url(#workflowArrow)");

      edgesGroup.appendChild(hit);
      edgesGroup.appendChild(path);

      if (t.name) {
        const text = document.createElementNS("http://www.w3.org/2000/svg", "text");
        text.classList.add("workflow-edge-label");
        const textPath = document.createElementNS("http://www.w3.org/2000/svg", "textPath");
        textPath.setAttributeNS("http://www.w3.org/1999/xlink", "href", `#${pathId}`);
        textPath.setAttribute("startOffset", "50%");
        textPath.setAttribute("text-anchor", "middle");
        textPath.textContent = t.name;
        text.appendChild(textPath);
        edgesGroup.appendChild(text);
      }
    });
  }

  function renderSelectionPanel() {
    const selectedStatus = getSelectedStatus();
    const selectedTransition = getSelectedTransition();

    if (!selectionEmpty || !statusEditor || !transitionEditor) return;

    if (!selectedStatus && !selectedTransition) {
      selectionEmpty.hidden = false;
      statusEditor.hidden = true;
      transitionEditor.hidden = true;
      if (rulesList) rulesList.innerHTML = "";
      return;
    }

    selectionEmpty.hidden = true;

    if (selectedStatus) {
      statusEditor.hidden = false;
      transitionEditor.hidden = true;
      if (statusLabelInput) statusLabelInput.value = selectedStatus.label || "";
      if (statusCategorySelect) statusCategorySelect.value = normalizeCategory(selectedStatus.category);
      if (rulesList) rulesList.innerHTML = "";
      return;
    }

    statusEditor.hidden = true;
    transitionEditor.hidden = false;
    if (transitionNameInput) transitionNameInput.value = selectedTransition?.name || "";
    if (transitionRuleInput) transitionRuleInput.value = selectedTransition?.rulesSummary || "";
    renderRuleCards(selectedTransition);
  }

  function renderRuleCards(selectedTransition) {
    if (!rulesList) return;
    if (!selectedTransition) {
      rulesList.innerHTML = "";
      return;
    }

    const text = (selectedTransition.rulesSummary || "").trim();
    const rules = text.length > 0
      ? text.split(/[.;]\s*/).filter((x) => x.length > 0)
      : ["Restrict transition", "Validate details", "Perform actions"];

    rulesList.innerHTML = "";
    rules.forEach((rule, index) => {
      const card = document.createElement("div");
      card.className = "workflow-rule-card";
      card.innerHTML = `
        <div class="workflow-rule-title">${index + 1}. ${escapeHtml(rule)}</div>
        <div class="workflow-rule-sub">Rule applies when moving to ${escapeHtml(getStatusLabel(selectedTransition.toStatusKey))}</div>
      `;
      rulesList.appendChild(card);
    });
  }

  function getStatusByKey(key) {
    return state.statuses.find((s) => s.key === key) || null;
  }

  function getStatusLabel(statusKey) {
    return state.statuses.find((s) => s.key === statusKey)?.label || statusKey;
  }

  function anchorRight(status) {
    return { x: status.x + NODE_W, y: status.y + NODE_H / 2 };
  }

  function anchorLeft(status) {
    return { x: status.x, y: status.y + NODE_H / 2 };
  }

  function bezier(x1, y1, x2, y2) {
    const dx = Math.max(80, Math.abs(x2 - x1) / 2);
    const c1x = x1 + dx;
    const c2x = x2 - dx;
    return `M ${x1} ${y1} C ${c1x} ${y1}, ${c2x} ${y2}, ${x2} ${y2}`;
  }

  function syncToInput() {
    workflowInput.value = JSON.stringify(state);
  }

  function escapeHtml(value) {
    return String(value || "").replace(/[&<>"']/g, (char) => {
      switch (char) {
        case "&": return "&amp;";
        case "<": return "&lt;";
        case ">": return "&gt;";
        case "\"": return "&quot;";
        default: return "&#39;";
      }
    });
  }

  function escapeCss(value) {
    return String(value || "").replace(/[^a-z0-9_-]/gi, "");
  }

  function cssEscape(value) {
    if (window.CSS && typeof window.CSS.escape === "function") {
      return window.CSS.escape(value);
    }
    return String(value).replace(/["\\#.:?\\[\\]\\s]/g, "\\$&");
  }
})();
