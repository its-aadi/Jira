(function () {
  const form = document.getElementById("backlog-assign-form");
  const issueIdInput = document.getElementById("backlog-assign-issue-id");
  const sprintIdInput = document.getElementById("backlog-assign-sprint-id");
  const zones = document.querySelectorAll(".sprint-drop-zone[data-sprint-id]");
  const rows = document.querySelectorAll(".backlog-issue-draggable[draggable]");

  function clearHighlights() {
    zones.forEach(function (zone) {
      zone.classList.remove("board-drag-over");
    });
  }

  rows.forEach(function (row) {
    row.addEventListener("dragstart", function (e) {
      const id = row.getAttribute("data-issue-id");
      if (id) {
        e.dataTransfer.setData("text/plain", id);
        e.dataTransfer.effectAllowed = "move";
      }
    });

    row.addEventListener("dragend", clearHighlights);
  });

  zones.forEach(function (zone) {
    zone.addEventListener("dragenter", function (e) {
      e.preventDefault();
      zone.classList.add("board-drag-over");
    });

    zone.addEventListener("dragleave", function (e) {
      if (!zone.contains(e.relatedTarget)) {
        zone.classList.remove("board-drag-over");
      }
    });

    zone.addEventListener("dragover", function (e) {
      e.preventDefault();
      e.dataTransfer.dropEffect = "move";
    });

    zone.addEventListener("drop", function (e) {
      e.preventDefault();
      clearHighlights();

      const issueId = e.dataTransfer.getData("text/plain");
      const sprintId = zone.getAttribute("data-sprint-id");
      if (!issueId || !sprintId || !issueIdInput || !sprintIdInput || !form) {
        return;
      }

      issueIdInput.value = issueId;
      sprintIdInput.value = sprintId;
      form.requestSubmit();
    });
  });

  document.querySelectorAll(".backlog-sprint-select").forEach(function (select) {
    select.addEventListener("change", function () {
      if (!select.value) {
        return;
      }

      const assignForm = select.closest(".backlog-assign-form");
      if (assignForm) {
        assignForm.requestSubmit();
      }
    });
  });
})();
