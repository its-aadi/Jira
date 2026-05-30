(function () {
    var config = window.workopsTimesheetReminder;
    if (!config || config.disabled) {
        return;
    }

    var intervalMs = Math.max(1, config.intervalMinutes || 60) * 60 * 1000;
    var snoozeMs = Math.max(1, config.snoozeMinutes || 60) * 60 * 1000;
    var userId = String(config.userId || '');
    var weekendDays = Array.isArray(config.weekendDays) ? config.weekendDays : ['Saturday', 'Sunday'];
    var dayNames = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
    var showing = false;

    function snoozeKey(reminder) {
        return 'workops-timesheet-snooze-' + userId + '-' + reminder.reminderType + '-' + reminder.workDate;
    }

    function clearSnoozeKeysForOtherUsers() {
        if (!userId) {
            return;
        }

        var prefix = 'workops-timesheet-snooze-';
        var ownPrefix = prefix + userId + '-';

        for (var i = sessionStorage.length - 1; i >= 0; i--) {
            var key = sessionStorage.key(i);
            if (key && key.indexOf(prefix) === 0 && key.indexOf(ownPrefix) !== 0) {
                sessionStorage.removeItem(key);
            }
        }
    }

    clearSnoozeKeysForOtherUsers();

    function parseIsoDate(isoDate) {
        if (!isoDate) {
            return null;
        }

        var parts = isoDate.split('-');
        if (parts.length !== 3) {
            return null;
        }

        var date = new Date(Number(parts[0]), Number(parts[1]) - 1, Number(parts[2]), 12, 0, 0);
        return isNaN(date.getTime()) ? null : date;
    }

    function isWeekendDate(isoDate) {
        var date = parseIsoDate(isoDate);
        if (!date) {
            return false;
        }

        var dayName = dayNames[date.getDay()];
        return weekendDays.some(function (name) {
            return String(name).toLowerCase() === dayName.toLowerCase();
        });
    }

    function isWeekendToday() {
        var today = new Date();
        today.setHours(12, 0, 0, 0);
        return isWeekendDate(
            today.getFullYear() + '-'
            + String(today.getMonth() + 1).padStart(2, '0') + '-'
            + String(today.getDate()).padStart(2, '0')
        );
    }

    function isSnoozed(reminder) {
        if (!reminder || !reminder.show) {
            return true;
        }

        var raw = sessionStorage.getItem(snoozeKey(reminder));
        if (!raw) {
            return false;
        }

        var snoozedAt = parseInt(raw, 10);
        return !isNaN(snoozedAt) && (Date.now() - snoozedAt) < snoozeMs;
    }

    function snooze(reminder) {
        sessionStorage.setItem(snoozeKey(reminder), String(Date.now()));
    }

    function escapeHtml(value) {
        return String(value || '')
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    }

    function formatWorkDate(isoDate) {
        var date = parseIsoDate(isoDate);
        if (!date) {
            return isoDate || '';
        }

        return date.toLocaleDateString(undefined, {
            weekday: 'long',
            year: 'numeric',
            month: 'long',
            day: 'numeric'
        });
    }

    function buildReminderHtml(kindLabel, formattedDate, message) {
        return ''
            + '<div class="WorkOps-swal-card WorkOps-timesheet-reminder-body">'
            + '  <div class="WorkOps-swal-card-header">'
            + '    <span class="WorkOps-swal-card-icon" aria-hidden="true">'
            + '      <svg width="20" height="20" viewBox="0 0 24 24" fill="none">'
            + '        <path d="M8 2v3M16 2v3M4 9h16M5 5h14a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/>'
            + '        <path d="M8 13h4M8 17h8" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/>'
            + '      </svg>'
            + '    </span>'
            + '    <div class="WorkOps-swal-card-heading">'
            + '      <span class="WorkOps-timesheet-reminder-badge">' + escapeHtml(kindLabel) + '</span>'
            + (formattedDate
                ? '      <p class="WorkOps-timesheet-reminder-date">' + escapeHtml(formattedDate) + '</p>'
                : '')
            + '    </div>'
            + '  </div>'
            + '  <p class="WorkOps-timesheet-reminder-message">' + message + '</p>'
            + '</div>';
    }

    function waitForSwalIdle(callback) {
        var attempts = 0;

        function tick() {
            if (typeof Swal === 'undefined') {
                return;
            }

            if (!Swal.isVisible()) {
                callback();
                return;
            }

            if (++attempts < 100) {
                setTimeout(tick, 150);
            }
        }

        tick();
    }

    function shouldSkipReminder(reminder) {
        if (isWeekendToday()) {
            return true;
        }

        if (reminder && reminder.workDate && isWeekendDate(reminder.workDate)) {
            return true;
        }

        return false;
    }

    function showPopup(reminder) {
        if (!reminder || !reminder.show || isSnoozed(reminder) || showing || shouldSkipReminder(reminder)) {
            return;
        }

        if (typeof Swal === 'undefined') {
            return;
        }

        waitForSwalIdle(function () {
            if (!reminder || !reminder.show || isSnoozed(reminder) || showing || Swal.isVisible() || shouldSkipReminder(reminder)) {
                return;
            }

            showing = true;
            var dateQuery = reminder.workDate ? ('?date=' + encodeURIComponent(reminder.workDate)) : '';
            var kindLabel = reminder.reminderType === 'yesterday' ? 'Previous day' : 'Today';
            var formattedDate = formatWorkDate(reminder.workDate);
            var message = escapeHtml(reminder.message || 'Please fill in your timesheet when you have a moment.');

            Swal.fire({
                title: 'Timesheet reminder',
                html: buildReminderHtml(kindLabel, formattedDate, message),
                showCancelButton: true,
                confirmButtonText: 'Fill timesheet',
                cancelButtonText: 'Skip for now',
                reverseButtons: true,
                allowOutsideClick: false,
                allowEscapeKey: false,
                focusConfirm: true,
                customClass: {
                    container: 'WorkOps-swal-container',
                    popup: 'WorkOps-swal-popup WorkOps-timesheet-reminder-popup',
                    title: 'WorkOps-timesheet-reminder-title',
                    htmlContainer: 'WorkOps-timesheet-reminder-content',
                    actions: 'WorkOps-swal-actions WorkOps-timesheet-reminder-actions',
                    confirmButton: 'WorkOps-swal-btn WorkOps-swal-btn-primary WorkOps-timesheet-reminder-confirm',
                    cancelButton: 'WorkOps-swal-btn WorkOps-swal-btn-secondary WorkOps-timesheet-reminder-cancel'
                },
                backdrop: 'rgba(9, 30, 66, 0.45)'
            }).then(function (result) {
                showing = false;

                if (result.isConfirmed) {
                    window.location.assign('/Timesheets' + dateQuery);
                    return;
                }

                if (result.dismiss === Swal.DismissReason.cancel) {
                    snooze(reminder);
                }
            });
        });
    }

    function normalizeReminder(data) {
        if (!data) {
            return { show: false };
        }

        return {
            show: !!data.show,
            reminderType: data.reminderType || data.ReminderType || '',
            workDate: data.workDate || data.WorkDate || '',
            message: data.message || data.Message || ''
        };
    }

    function fetchReminder() {
        return fetch('/api/timesheets/reminder', { method: 'GET', credentials: 'same-origin' })
            .then(function (response) {
                if (response.status === 401) {
                    return { show: false };
                }

                if (!response.ok) {
                    return { show: false };
                }

                return response.json();
            })
            .catch(function () {
                return { show: false };
            });
    }

    function checkReminder(useInitial) {
        if (isWeekendToday()) {
            return;
        }

        if (useInitial && config.initial) {
            showPopup(normalizeReminder(config.initial));
            return;
        }

        fetchReminder().then(function (data) {
            showPopup(normalizeReminder(data));
        });
    }

    checkReminder(true);

    setInterval(function () {
        checkReminder(false);
    }, intervalMs);

    document.addEventListener('visibilitychange', function () {
        if (document.visibilityState === 'visible') {
            checkReminder(false);
        }
    });
})();
