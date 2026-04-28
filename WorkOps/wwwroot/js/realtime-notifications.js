(function () {
  var bell = document.getElementById("realtimeNotificationsBell");
  if (!bell || !window.signalR) {
    return;
  }

  var userId = bell.getAttribute("data-user-id");
  if (!userId) {
    return;
  }

  var unreadCount = parseInt(bell.getAttribute("data-initial-unread") || "0", 10);
  if (Number.isNaN(unreadCount) || unreadCount < 0) {
    unreadCount = 0;
  }
  var serviceWorkerRegistration = null;
  var notificationPromptShownKey = "workops.notifications.nativePromptShown";
  var notificationIconUrl = "/images/workops-notification-icon.svg";

  function supportsBrowserNotifications() {
    return (
      "Notification" in window &&
      "serviceWorker" in navigator &&
      window.isSecureContext
    );
  }

  function toAbsoluteUrl(url) {
    try {
      return new URL(url || "/", window.location.origin).toString();
    } catch (_error) {
      return window.location.origin + "/";
    }
  }

  async function registerNotificationsServiceWorker() {
    if (!supportsBrowserNotifications()) {
      return null;
    }

    try {
      serviceWorkerRegistration = await navigator.serviceWorker.register(
        "/sw-notifications.js",
        { scope: "/" }
      );
      return serviceWorkerRegistration;
    } catch (_error) {
      return null;
    }
  }

  async function requestNotificationsPermission() {
    if (!supportsBrowserNotifications()) {
      return "unsupported";
    }

    if (Notification.permission === "granted") {
      return "granted";
    }

    if (Notification.permission === "denied") {
      return "denied";
    }

    return Notification.requestPermission();
  }

  function urlBase64ToUint8Array(base64String) {
    var padding = "=".repeat((4 - (base64String.length % 4)) % 4);
    var base64 = (base64String + padding).replace(/-/g, "+").replace(/_/g, "/");
    var rawData = atob(base64);
    var outputArray = new Uint8Array(rawData.length);
    for (var i = 0; i < rawData.length; i += 1) {
      outputArray[i] = rawData.charCodeAt(i);
    }
    return outputArray;
  }

  function uint8ArrayToBase64(bytes) {
    var binary = "";
    for (var i = 0; i < bytes.length; i += 1) {
      binary += String.fromCharCode(bytes[i]);
    }
    return btoa(binary);
  }

  async function getPushPublicKey() {
    var response = await fetch("/api/notifications/push/public-key", {
      method: "GET",
      credentials: "same-origin"
    });

    if (!response.ok) {
      return null;
    }

    var body = await response.json();
    return body && body.publicKey ? body.publicKey : null;
  }

  function subscriptionToDto(subscription) {
    var json = subscription.toJSON();
    var p256dhKey = subscription.getKey("p256dh");
    var authKey = subscription.getKey("auth");

    return {
      endpoint: json.endpoint,
      keys: {
        p256dh: p256dhKey ? uint8ArrayToBase64(new Uint8Array(p256dhKey)) : "",
        auth: authKey ? uint8ArrayToBase64(new Uint8Array(authKey)) : ""
      }
    };
  }

  async function syncSubscriptionToServer(subscription) {
    if (!subscription) {
      return;
    }

    await fetch("/api/notifications/push/subscribe", {
      method: "POST",
      credentials: "same-origin",
      headers: {
        "Content-Type": "application/json"
      },
      body: JSON.stringify(subscriptionToDto(subscription))
    });
  }

  async function ensurePushSubscription(registration) {
    if (!registration || Notification.permission !== "granted") {
      return;
    }

    var vapidPublicKey = await getPushPublicKey();
    if (!vapidPublicKey) {
      return;
    }

    var subscription = await registration.pushManager.getSubscription();
    if (!subscription) {
      subscription = await registration.pushManager.subscribe({
        userVisibleOnly: true,
        applicationServerKey: urlBase64ToUint8Array(vapidPublicKey)
      });
    }

    await syncSubscriptionToServer(subscription);
  }

  function markNativePromptShown() {
    localStorage.setItem(notificationPromptShownKey, "1");
  }

  function shouldShowNativePrompt() {
    return localStorage.getItem(notificationPromptShownKey) !== "1";
  }

  async function promptForNotifications(registration) {
    if (!registration || !supportsBrowserNotifications()) {
      return;
    }

    markNativePromptShown();
    var permission = await requestNotificationsPermission();
    if (permission === "granted") {
      await ensurePushSubscription(registration);
    }
  }

  function requestNativePromptOnFirstInteraction(registration) {
    if (!registration || Notification.permission !== "default" || !shouldShowNativePrompt()) {
      return;
    }

    var triggered = false;
    var triggerPrompt = function () {
      if (triggered) {
        return;
      }

      triggered = true;
      window.removeEventListener("pointerdown", triggerPrompt, true);
      window.removeEventListener("keydown", triggerPrompt, true);
      promptForNotifications(registration).catch(function () {
        // no-op
      });
    };

    window.addEventListener("pointerdown", triggerPrompt, true);
    window.addEventListener("keydown", triggerPrompt, true);
  }

  async function setupPushNotifications(registration) {
    if (!registration || !supportsBrowserNotifications()) {
      return;
    }

    if (Notification.permission === "granted") {
      await ensurePushSubscription(registration);
      return;
    }

    if (Notification.permission === "default") {
      requestNativePromptOnFirstInteraction(registration);
    }
  }

  function ensureBadge() {
    var badge = bell.querySelector(".navbar-left-notification-badge");
    if (!badge) {
      badge = document.createElement("span");
      badge.className = "navbar-left-notification-badge";
      bell.appendChild(badge);
    }
    return badge;
  }

  function renderBadge() {
    if (unreadCount > 0) {
      bell.classList.add("has-unread");
      var badge = ensureBadge();
      badge.textContent = String(Math.min(unreadCount, 99));
    } else {
      bell.classList.remove("has-unread");
      var existing = bell.querySelector(".navbar-left-notification-badge");
      if (existing) {
        existing.remove();
      }
    }
  }

  function escapeHtml(value) {
    return String(value || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function prependNotificationItem(payload) {
    var list = document.querySelector(".notifications-list");
    if (!list) {
      return;
    }

    var empty = document.querySelector(".WorkOps-empty");
    if (empty) {
      empty.remove();
    }

    var safeTitle = escapeHtml(payload.title);
    var safeBody = escapeHtml(payload.body);
    var safeUrl = escapeHtml(payload.url);
    var safeIssueKey = payload.issueKey ? escapeHtml(payload.issueKey) : "";
    var safeProjectKey = payload.projectKey ? escapeHtml(payload.projectKey) : "";
    var createdText = payload.createdUtc
      ? new Date(payload.createdUtc).toLocaleString()
      : new Date().toLocaleString();

    var tagsHtml = "";
    if (safeIssueKey || safeProjectKey) {
      tagsHtml += '<div class="notifications-item-tags">';
      if (safeIssueKey) {
        tagsHtml += '<span class="notifications-item-tag">#' + safeIssueKey + "</span>";
      }
      if (safeProjectKey) {
        tagsHtml += '<span class="notifications-item-tag">#' + safeProjectKey + "</span>";
      }
      tagsHtml += "</div>";
    }

    var wrapper = document.createElement("div");
    wrapper.innerHTML =
      '<a href="' + safeUrl + '" class="notifications-item notifications-item-link is-unread">' +
      '<div class="notifications-item-top">' +
      '<span class="notifications-item-title">' + safeTitle + "</span>" +
      '<span class="notifications-item-time">' + escapeHtml(createdText) + "</span>" +
      "</div>" +
      '<div class="notifications-item-body">' + safeBody + "</div>" +
      tagsHtml +
      "</a>";

    var item = wrapper.firstChild;
    if (item) {
      list.insertBefore(item, list.firstChild);
    }
  }

  function onNotificationReceived(payload) {
    unreadCount += 1;
    renderBadge();
    prependNotificationItem(payload || {});
    showBrowserNotification(payload || {});
  }

  async function showBrowserNotification(payload) {
    if (!supportsBrowserNotifications()) {
      return;
    }

    if (Notification.permission !== "granted") {
      return;
    }

    // Avoid duplicate noise when user is actively on the tab.
    if (!document.hidden && document.hasFocus()) {
      return;
    }

    var registration =
      serviceWorkerRegistration || (await navigator.serviceWorker.getRegistration("/"));
    if (!registration) {
      return;
    }

    var notificationTitle = payload.title || "New notification";
    var destinationUrl = toAbsoluteUrl(payload.url);
    var body = payload.body || "";
    var tags = [];
    if (payload.issueKey) {
      tags.push("#" + payload.issueKey);
    }
    if (payload.projectKey) {
      tags.push("#" + payload.projectKey);
    }

    if (tags.length > 0) {
      body = body ? body + " " + tags.join(" ") : tags.join(" ");
    }

    registration.showNotification(notificationTitle, {
      body: body,
      tag: "workops-user-" + userId,
      renotify: true,
      icon: notificationIconUrl,
      badge: notificationIconUrl,
      data: {
        url: destinationUrl
      }
    });
  }

  var connection = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/notifications")
    .withAutomaticReconnect()
    .build();

  connection.on("notificationReceived", onNotificationReceived);
  connection
    .start()
    .catch(function () {
      // Silently fail and keep polling-based UX.
    });

  registerNotificationsServiceWorker()
    .then(function (registration) {
      return setupPushNotifications(registration);
    })
    .catch(function () {
      // no-op
    });

  bell.addEventListener("click", function () {
    registerNotificationsServiceWorker()
      .then(function (registration) {
        if (!registration) {
          return;
        }
        return promptForNotifications(registration);
      })
      .catch(function () {
        // no-op
      });
  });

  renderBadge();
})();
