(function () {
  const form = document.getElementById("board-move-form");
  if (!form) {
    return;
  }

  const issueIdInput = document.getElementById("board-move-issue-id");
  const statusInput = document.getElementById("board-move-to-status");
  const bodies = document.querySelectorAll(".WorkOps-list-body[data-drop-status]");
  const cards = document.querySelectorAll(".WorkOps-issue-card-draggable[draggable]");

  function clearHighlights() {
    bodies.forEach(function (b) {
      b.classList.remove("board-drag-over");
    });
  }

  cards.forEach(function (card) {
    card.addEventListener("dragstart", function (e) {
      const id = card.getAttribute("data-issue-id");
      if (id) {
        e.dataTransfer.setData("text/plain", id);
        e.dataTransfer.effectAllowed = "move";
      }
    });

    card.addEventListener("dragend", clearHighlights);
  });

  bodies.forEach(function (body) {
    body.addEventListener("dragenter", function (e) {
      e.preventDefault();
      body.classList.add("board-drag-over");
    });

    body.addEventListener("dragleave", function (e) {
      if (!body.contains(e.relatedTarget)) {
        body.classList.remove("board-drag-over");
      }
    });

    body.addEventListener("dragover", function (e) {
      e.preventDefault();
      e.dataTransfer.dropEffect = "move";
    });

    body.addEventListener("drop", function (e) {
      e.preventDefault();
      clearHighlights();

      const issueId = e.dataTransfer.getData("text/plain");
      const toStatus = body.getAttribute("data-drop-status");
      if (!issueId || !toStatus || !issueIdInput || !statusInput) {
        return;
      }

      issueIdInput.value = issueId;
      statusInput.value = toStatus;
      form.requestSubmit();
    });
  });
})();
