(function () {
  var root = document.getElementById("issueCollaborationRoot");
  if (!root || !window.signalR) {
    return;
  }

  var issueId = parseInt(root.getAttribute("data-issue-id") || "", 10);
  var userId = parseInt(root.getAttribute("data-user-id") || "", 10);
  if (!issueId || !userId) {
    return;
  }

  var presenceStrip = document.getElementById("issuePresenceStrip");
  var lockBanner = document.getElementById("issueEditLockBanner");
  var descriptionField = document.getElementById("Edit_Description");

  function escapeHtml(value) {
    return String(value || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function readProp(obj, camelKey, pascalKey) {
    if (!obj) {
      return undefined;
    }
    if (obj[camelKey] !== undefined) {
      return obj[camelKey];
    }
    return obj[pascalKey];
  }

  function renderPresence(users) {
    if (!presenceStrip) {
      return;
    }

    users = users || [];
    var count = users.length;
    if (count === 0) {
      presenceStrip.textContent = "";
      presenceStrip.hidden = true;
      return;
    }

    var label = count === 1 ? "1 person viewing" : count + " people viewing";
    var names = users
      .map(function (user) {
        return readProp(user, "displayName", "DisplayName") || "User";
      })
      .map(escapeHtml)
      .join(", ");

    presenceStrip.hidden = false;
    presenceStrip.innerHTML =
      "<span class=\"issue-presence-count\">" +
      escapeHtml(label) +
      "</span> <span class=\"issue-presence-names\">" +
      names +
      "</span>";
  }

  function applyFieldLock(lockInfo) {
    if (!descriptionField) {
      return;
    }

    if (!lockInfo) {
      descriptionField.removeAttribute("readonly");
      if (lockBanner) {
        lockBanner.hidden = true;
        lockBanner.textContent = "";
      }
      return;
    }

    var fieldName = readProp(lockInfo, "fieldName", "FieldName");
    if (fieldName !== "description") {
      return;
    }

    var lockUserId = parseInt(readProp(lockInfo, "userId", "UserId"), 10);
    if (lockUserId !== userId) {
      descriptionField.setAttribute("readonly", "readonly");
      if (lockBanner) {
        var displayName =
          readProp(lockInfo, "userDisplayName", "UserDisplayName") || "Someone";
        lockBanner.hidden = false;
        lockBanner.textContent = displayName + " is editing the description";
      }
      return;
    }

    descriptionField.removeAttribute("readonly");
    if (lockBanner) {
      lockBanner.hidden = true;
      lockBanner.textContent = "";
    }
  }

  var connection = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/collaborations")
    .withAutomaticReconnect()
    .build();

  connection.on("presenceUpdated", renderPresence);
  connection.on("fieldLockChanged", applyFieldLock);

  connection.onreconnected(function () {
    connection.invoke("JoinIssue", issueId).catch(function () {
      // no-op
    });
  });

  connection
    .start()
    .then(function () {
      return connection.invoke("JoinIssue", issueId);
    })
    .catch(function () {
      // Silently fail and keep static issue UX.
    });

  window.addEventListener("beforeunload", function () {
    connection.invoke("LeaveIssue", issueId).catch(function () {
      // no-op
    });
  });

  if (descriptionField) {
    descriptionField.addEventListener("focus", function () {
      connection.invoke("BeginEditing", issueId, "description").catch(function () {
        // no-op
      });
    });

    descriptionField.addEventListener("blur", function () {
      connection.invoke("EndEditing", issueId, "description").catch(function () {
        // no-op
      });
    });
  }
})();
