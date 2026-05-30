(function () {
    function init() {
        var config = window.teamTimesheetExport;
        var downloadBtn = document.getElementById('teamTimesheetDownloadBtn');
        if (!config || !downloadBtn) {
            return;
        }

        if (typeof Swal === 'undefined') {
            return;
        }

        function pad(value) {
            return String(value).padStart(2, '0');
        }

        function formatDate(date) {
            return date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate());
        }

        function parseDate(value) {
            if (!value) {
                return null;
            }

            var parts = value.split('-');
            if (parts.length !== 3) {
                return null;
            }

            var date = new Date(Number(parts[0]), Number(parts[1]) - 1, Number(parts[2]), 12, 0, 0);
            return isNaN(date.getTime()) ? null : date;
        }

        function getWeekStart(date) {
            var day = date.getDay();
            var diff = (day + 6) % 7;
            var start = new Date(date);
            start.setHours(12, 0, 0, 0);
            start.setDate(start.getDate() - diff);
            return start;
        }

        function getWeekEnd(date) {
            var start = getWeekStart(date);
            var end = new Date(start);
            end.setDate(end.getDate() + 6);
            return end;
        }

        function getMonthStart(date) {
            return new Date(date.getFullYear(), date.getMonth(), 1, 12, 0, 0);
        }

        function getMonthEnd(date) {
            return new Date(date.getFullYear(), date.getMonth() + 1, 0, 12, 0, 0);
        }

        function formatDisplayDate(date) {
            return date.toLocaleDateString('en-US', {
                weekday: 'short',
                month: 'short',
                day: 'numeric',
                year: 'numeric'
            });
        }

        function formatExportRange(fromDate, toDate) {
            if (!fromDate || !toDate) {
                return '';
            }

            if (formatDate(fromDate) === formatDate(toDate)) {
                return 'Exporting: ' + formatDisplayDate(fromDate);
            }

            return 'Exporting: ' + formatDisplayDate(fromDate) + ' – ' + formatDisplayDate(toDate);
        }

        function dateToWeekInputValue(date) {
            var utc = new Date(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()));
            var dayNum = utc.getUTCDay() || 7;
            utc.setUTCDate(utc.getUTCDate() + 4 - dayNum);
            var yearStart = new Date(Date.UTC(utc.getUTCFullYear(), 0, 1));
            var weekNo = Math.ceil((((utc - yearStart) / 86400000) + 1) / 7);
            return utc.getUTCFullYear() + '-W' + pad(weekNo);
        }

        function weekInputValueToMonday(weekValue) {
            var match = /^(\d{4})-W(\d{2})$/.exec(weekValue || '');
            if (!match) {
                return null;
            }

            var year = Number(match[1]);
            var week = Number(match[2]);
            var jan4 = new Date(year, 0, 4, 12, 0, 0);
            var jan4Day = jan4.getDay() || 7;
            var monday = new Date(jan4);
            monday.setDate(jan4.getDate() - jan4Day + 1 + (week - 1) * 7);
            monday.setHours(12, 0, 0, 0);
            return monday;
        }

        function buildExportHtml() {
            var defaultWeekValue = dateToWeekInputValue(parseDate(config.weekStart) || new Date());

            return ''
                + '<div class="team-ts-export-form">'
                + '  <div class="team-ts-export-field team-ts-export-range-field">'
                + '    <label for="exportRangeType">Range</label>'
                + '    <select id="exportRangeType">'
                + '      <option value="daily" selected>Daily</option>'
                + '      <option value="weekly">Weekly</option>'
                + '      <option value="monthly">Monthly</option>'
                + '      <option value="custom">Custom range</option>'
                + '    </select>'
                + '  </div>'
                + '  <div class="team-ts-export-fields">'
                + '    <div class="team-ts-export-field" data-range="daily">'
                + '      <label for="exportDailyDate">Day</label>'
                + '      <input type="date" id="exportDailyDate" value="' + config.today + '" />'
                + '      <p class="team-ts-export-preview" id="exportDailyPreview"></p>'
                + '    </div>'
                + '    <div class="team-ts-export-field d-none" data-range="weekly">'
                + '      <label for="exportWeeklyWeek">Week</label>'
                + '      <input type="week" id="exportWeeklyWeek" value="' + defaultWeekValue + '" />'
                + '      <p class="team-ts-export-preview" id="exportWeeklyPreview"></p>'
                + '    </div>'
                + '    <div class="team-ts-export-field d-none" data-range="monthly">'
                + '      <label for="exportMonthlyDate">Month</label>'
                + '      <input type="month" id="exportMonthlyDate" value="' + config.weekStart.slice(0, 7) + '" />'
                + '      <p class="team-ts-export-preview" id="exportMonthlyPreview"></p>'
                + '    </div>'
                + '    <div class="team-ts-export-field d-none" data-range="custom">'
                + '      <label for="exportDateFrom">Start date</label>'
                + '      <input type="date" id="exportDateFrom" value="' + config.weekStart + '" />'
                + '      <label for="exportDateTo">End date</label>'
                + '      <input type="date" id="exportDateTo" value="' + config.weekEnd + '" />'
                + '      <p class="team-ts-export-preview" id="exportCustomPreview"></p>'
                + '    </div>'
                + '  </div>'
                + '</div>';
        }

        function getSelectedRangeType(container) {
            var select = container.querySelector('#exportRangeType');
            return select ? select.value : 'daily';
        }

        function updateWeeklyPreview(container) {
            var preview = container.querySelector('#exportWeeklyPreview');
            var weekInput = container.querySelector('#exportWeeklyWeek');
            if (!preview || !weekInput) {
                return;
            }

            var monday = weekInputValueToMonday(weekInput.value) || parseDate(config.weekStart);
            if (!monday) {
                preview.textContent = '';
                return;
            }

            monday = getWeekStart(monday);
            var sunday = getWeekEnd(monday);
            preview.textContent = formatExportRange(monday, sunday);
        }

        function updateDailyPreview(container) {
            var preview = container.querySelector('#exportDailyPreview');
            var input = container.querySelector('#exportDailyDate');
            if (!preview || !input) {
                return;
            }

            var date = parseDate(input.value) || parseDate(config.today);
            preview.textContent = date ? formatExportRange(date, date) : '';
        }

        function updateMonthlyPreview(container) {
            var preview = container.querySelector('#exportMonthlyPreview');
            var input = container.querySelector('#exportMonthlyDate');
            if (!preview || !input || !input.value) {
                if (preview) {
                    preview.textContent = '';
                }
                return;
            }

            var parts = input.value.split('-');
            var monthDate = new Date(Number(parts[0]), Number(parts[1]) - 1, 1, 12, 0, 0);
            var from = getMonthStart(monthDate);
            var to = getMonthEnd(monthDate);
            preview.textContent = formatExportRange(from, to);
        }

        function updateCustomPreview(container) {
            var preview = container.querySelector('#exportCustomPreview');
            var fromInput = container.querySelector('#exportDateFrom');
            var toInput = container.querySelector('#exportDateTo');
            if (!preview || !fromInput || !toInput) {
                return;
            }

            var fromDate = parseDate(fromInput.value);
            var toDate = parseDate(toInput.value);
            if (!fromDate || !toDate) {
                preview.textContent = '';
                return;
            }

            if (fromDate > toDate) {
                preview.textContent = 'End date must be on or after the start date.';
                preview.classList.add('is-error');
                return;
            }

            preview.classList.remove('is-error');
            preview.textContent = formatExportRange(fromDate, toDate);
        }

        function updateExportPreview(container) {
            var rangeType = getSelectedRangeType(container);
            if (rangeType === 'daily') {
                updateDailyPreview(container);
            } else if (rangeType === 'weekly') {
                updateWeeklyPreview(container);
            } else if (rangeType === 'monthly') {
                updateMonthlyPreview(container);
            } else if (rangeType === 'custom') {
                updateCustomPreview(container);
            }
        }

        function updateRangeFields(container) {
            var rangeType = getSelectedRangeType(container);
            container.querySelectorAll('.team-ts-export-fields .team-ts-export-field').forEach(function (field) {
                field.classList.toggle('d-none', field.getAttribute('data-range') !== rangeType);
            });
            updateExportPreview(container);
        }

        function bindExportPreviewListeners(container) {
            var rangeSelect = container.querySelector('#exportRangeType');
            if (rangeSelect) {
                rangeSelect.addEventListener('change', function () {
                    updateRangeFields(container);
                });
            }

            var dailyInput = container.querySelector('#exportDailyDate');
            if (dailyInput) {
                dailyInput.addEventListener('change', function () {
                    updateDailyPreview(container);
                });
            }

            var weekInput = container.querySelector('#exportWeeklyWeek');
            if (weekInput) {
                weekInput.addEventListener('change', function () {
                    updateWeeklyPreview(container);
                });
                weekInput.addEventListener('input', function () {
                    updateWeeklyPreview(container);
                });
            }

            var monthInput = container.querySelector('#exportMonthlyDate');
            if (monthInput) {
                monthInput.addEventListener('change', function () {
                    updateMonthlyPreview(container);
                });
            }

            var fromInput = container.querySelector('#exportDateFrom');
            var toInput = container.querySelector('#exportDateTo');
            if (fromInput) {
                fromInput.addEventListener('change', function () {
                    if (toInput && toInput.value && fromInput.value > toInput.value) {
                        toInput.value = fromInput.value;
                    }
                    updateCustomPreview(container);
                });
            }

            if (toInput) {
                toInput.addEventListener('change', function () {
                    if (fromInput && fromInput.value && toInput.value < fromInput.value) {
                        fromInput.value = toInput.value;
                    }
                    updateCustomPreview(container);
                });
            }
        }

        function resolveDateRange(container) {
            var rangeType = getSelectedRangeType(container);

            if (rangeType === 'daily') {
                var dailyDate = parseDate(container.querySelector('#exportDailyDate').value) || parseDate(config.today);
                return dailyDate ? { from: dailyDate, to: dailyDate } : null;
            }

            if (rangeType === 'weekly') {
                var weekInput = container.querySelector('#exportWeeklyWeek');
                var monday = weekInputValueToMonday(weekInput && weekInput.value) || parseDate(config.weekStart);
                if (!monday) {
                    return null;
                }

                monday = getWeekStart(monday);
                return { from: monday, to: getWeekEnd(monday) };
            }

            if (rangeType === 'monthly') {
                var monthValue = container.querySelector('#exportMonthlyDate').value;
                if (!monthValue) {
                    return null;
                }

                var monthParts = monthValue.split('-');
                var monthDate = new Date(Number(monthParts[0]), Number(monthParts[1]) - 1, 1, 12, 0, 0);
                return { from: getMonthStart(monthDate), to: getMonthEnd(monthDate) };
            }

            var fromDate = parseDate(container.querySelector('#exportDateFrom').value);
            var toDate = parseDate(container.querySelector('#exportDateTo').value);
            if (!fromDate || !toDate || fromDate > toDate) {
                return null;
            }

            return { from: fromDate, to: toDate };
        }

        function buildExportUrl(fromDate, toDate) {
            var url = new URL(config.exportUrl, window.location.origin);
            url.searchParams.set('handler', 'Export');
            url.searchParams.set('dateFrom', formatDate(fromDate));
            url.searchParams.set('dateTo', formatDate(toDate));

            if (config.memberUserId) {
                url.searchParams.set('memberUserId', String(config.memberUserId));
            }

            if (config.projectId) {
                url.searchParams.set('projectId', String(config.projectId));
            }

            return url.pathname + url.search;
        }

        function triggerDownload(url) {
            var link = document.createElement('a');
            link.href = url;
            link.style.display = 'none';
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
        }

        downloadBtn.addEventListener('click', function () {
            Swal.fire({
                title: 'Download timesheet',
                html: buildExportHtml(),
                showCancelButton: true,
                confirmButtonText: 'Download',
                cancelButtonText: 'Cancel',
                reverseButtons: true,
                focusConfirm: false,
                allowOutsideClick: false,
                allowEscapeKey: false,
                customClass: {
                    container: 'WorkOps-swal-container',
                    popup: 'WorkOps-swal-popup team-ts-export-popup',
                    title: 'WorkOps-timesheet-reminder-title',
                    htmlContainer: 'team-ts-export-popup-content',
                    actions: 'WorkOps-swal-actions team-ts-export-popup-actions',
                    confirmButton: 'WorkOps-swal-btn WorkOps-swal-btn-primary',
                    cancelButton: 'WorkOps-swal-btn WorkOps-swal-btn-secondary'
                },
                backdrop: 'rgba(9, 30, 66, 0.45)',
                didOpen: function () {
                    var popup = Swal.getHtmlContainer();
                    if (!popup) {
                        return;
                    }

                    bindExportPreviewListeners(popup);
                    updateRangeFields(popup);
                },
                preConfirm: function () {
                    var popup = Swal.getHtmlContainer();
                    if (!popup) {
                        return false;
                    }

                    var range = resolveDateRange(popup);
                    if (!range || !range.from || !range.to) {
                        Swal.showValidationMessage('Select a valid date range.');
                        return false;
                    }

                    return range;
                }
            }).then(function (result) {
                if (!result.isConfirmed || !result.value) {
                    return;
                }

                triggerDownload(buildExportUrl(result.value.from, result.value.to));
            });
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
