self.addEventListener("push", function (event) {
  var payload = {};
  if (event.data) {
    try {
      payload = event.data.json();
    } catch (_error) {
      payload = {};
    }
  }

  var title = payload.title || "WorkOps notification";
  var body = payload.body || "You have a new notification.";
  var tags = [];
  if (payload.issueKey) {
    tags.push("#" + payload.issueKey);
  }
  if (payload.projectKey) {
    tags.push("#" + payload.projectKey);
  }
  if (tags.length > 0) {
    body = body + " " + tags.join(" ");
  }

  var targetUrl = payload.url || "/";
  var notificationIconUrl = new URL("/images/workops-notification-icon.svg", self.location.origin).toString();
  event.waitUntil(
    self.registration.showNotification(title, {
      body: body,
      tag: "workops-push-" + (payload.id || "generic"),
      renotify: true,
      icon: notificationIconUrl,
      badge: notificationIconUrl,
      data: {
        url: targetUrl
      }
    })
  );
});

self.addEventListener("notificationclick", function (event) {
  event.notification.close();

  var targetUrl = "/";
  if (event.notification && event.notification.data && event.notification.data.url) {
    targetUrl = event.notification.data.url;
  }
  targetUrl = new URL(targetUrl, self.location.origin).toString();

  event.waitUntil(
    self.clients.matchAll({ type: "window", includeUncontrolled: true }).then(function (clients) {
      for (var i = 0; i < clients.length; i += 1) {
        var client = clients[i];
        if (client.url === targetUrl && "focus" in client) {
          return client.focus();
        }
      }

      if (clients.length > 0 && "navigate" in clients[0]) {
        return clients[0].navigate(targetUrl).then(function () {
          return clients[0].focus();
        });
      }

      if ("openWindow" in self.clients) {
        return self.clients.openWindow(targetUrl);
      }

      return undefined;
    })
  );
});
