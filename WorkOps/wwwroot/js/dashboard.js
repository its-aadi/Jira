/**
 * Workspace dashboard charts + KPI interactions.
 */
(function () {
  'use strict';

  if (typeof Chart === 'undefined') return;

  const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  const palette = {
    primary: '#0747a6',
    open: '#0052cc',
    done: '#36b37e',
    backlog: '#97a0af',
    inProgress: '#0052cc',
    inReview: '#6554c0',
    low: '#36b37e',
    medium: '#ffab00',
    high: '#de350b',
    text: '#5e6c84',
    textDark: '#172b4d',
    grid: '#ebecf0'
  };

  Chart.defaults.font.family = '"CircularStd", system-ui, sans-serif';
  Chart.defaults.color = palette.text;
  Chart.defaults.animation = reduceMotion ? false : { duration: 900, easing: 'easeOutQuart' };

  function sum(values) {
    return (values || []).reduce(function (a, b) {
      return a + (Number(b) || 0);
    }, 0);
  }

  function pct(part, total) {
    if (!total) return '0%';
    return Math.round((part / total) * 100) + '%';
  }

  function readActiveValue(chart, active) {
    if (!chart || !active) return 0;
    const dataset = chart.data.datasets[active.datasetIndex];
    if (!dataset) return 0;
    return Number(dataset.data[active.index]) || 0;
  }

  function formatActiveElement(chart, active, unitLabel) {
    const dataset = chart.data.datasets[active.datasetIndex];
    const value = readActiveValue(chart, active);
    const name = dataset?.label || chart.data.labels[active.index] || 'Item';
    const datasetTotal = sum(dataset?.data || []);
    const share = datasetTotal ? pct(value, datasetTotal) : '';
    const unit = unitLabel ? ' ' + unitLabel : '';
    return {
      name: name,
      text: name + ': ' + value + unit + (share ? ' (' + share + ')' : '')
    };
  }

  function attachDetailPanel(canvasId) {
    const canvas = document.getElementById(canvasId);
    if (!canvas) return null;
    const wrap = canvas.closest('.dashboard-chart-wrap');
    if (!wrap) return null;

    let panel = wrap.parentElement?.querySelector('[data-chart-detail="' + canvasId + '"]');
    if (!panel) {
      panel = document.createElement('div');
      panel.className = 'dashboard-chart-detail';
      panel.setAttribute('data-chart-detail', canvasId);
      panel.innerHTML =
        '<span class="dashboard-chart-detail-kicker">Details</span>' +
        '<span class="dashboard-chart-detail-label">Hover a segment to see counts and share</span>';
      wrap.insertAdjacentElement('afterend', panel);
    }

    let floater = wrap.querySelector('.dashboard-chart-tooltip');
    if (!floater) {
      floater = document.createElement('div');
      floater.className = 'dashboard-chart-tooltip';
      floater.setAttribute('role', 'tooltip');
      wrap.appendChild(floater);
    }

    return { panel: panel, floater: floater, wrap: wrap };
  }

  function formatElementLine(chart, element, unitLabel) {
    return formatActiveElement(chart, element, unitLabel);
  }

  function updateHoverUi(ui, chart, elements, event, unitLabel) {
    if (!ui) return;

    const labelEl = ui.panel.querySelector('.dashboard-chart-detail-label');
    if (!elements.length) {
      if (labelEl) labelEl.textContent = 'Hover a segment to see counts and share';
      ui.panel.classList.remove('is-active');
      ui.floater.style.opacity = '0';
      return;
    }

    ui.panel.classList.add('is-active');
    const lines = elements.map(function (el) {
      return formatElementLine(chart, el, unitLabel);
    });

    if (elements.length > 1) {
      const open = elements.find(function (e) {
        return chart.data.datasets[e.datasetIndex]?.label === 'Open';
      });
      const done = elements.find(function (e) {
        return chart.data.datasets[e.datasetIndex]?.label === 'Done';
      });
      if (open && done) {
        const openVal = readActiveValue(chart, open);
        const doneVal = readActiveValue(chart, done);
        const total = openVal + doneVal;
        lines.push({
          name: 'Total',
          text: 'Total ' + total + ' · ' + pct(doneVal, total) + ' done'
        });
      }
    }

    if (labelEl) labelEl.textContent = lines.map(function (l) { return l.text; }).join(' · ');

    const title = lines[0].name;
    ui.floater.innerHTML =
      '<div class="dashboard-chart-tooltip-title">' + title + '</div>' +
      lines.map(function (l) {
        return '<div class="dashboard-chart-tooltip-line">' + l.text + '</div>';
      }).join('');

    const x = typeof event.x === 'number'
      ? event.x
      : (event.native?.offsetX ?? 0);
    const y = typeof event.y === 'number'
      ? event.y
      : (event.native?.offsetY ?? 0);

    ui.floater.style.left = Math.max(60, Math.min(x, ui.wrap.clientWidth - 60)) + 'px';
    ui.floater.style.top = Math.max(20, y) + 'px';
    ui.floater.style.opacity = '1';
  }

  function makeHoverHandlers(canvasId, unitLabel, intersect) {
    const ui = attachDetailPanel(canvasId);
    return {
      interaction: {
        mode: 'nearest',
        intersect: intersect !== false
      },
      onHover: function (event, elements) {
        updateHoverUi(ui, event.chart, elements, event, unitLabel);
        const canvas = event.chart?.canvas;
        if (canvas) canvas.style.cursor = elements.length ? 'pointer' : 'default';
      }
    };
  }

  function wireChartLeave(chart, canvasId, unitLabel) {
    const ui = attachDetailPanel(canvasId);
    if (!chart?.canvas || !ui) return;
    chart.canvas.addEventListener('mouseleave', function () {
      updateHoverUi(ui, chart, [], { x: 0, y: 0 }, unitLabel);
      chart.canvas.style.cursor = 'default';
    });
  }

  function staggerDelay(index) {
    return reduceMotion ? 0 : Math.min(index * 80, 400);
  }

  function renderBar(canvasId, data, colors, horizontal, delayIndex) {
    const el = document.getElementById(canvasId);
    if (!el || !data?.labels?.length) return null;

    const hover = makeHoverHandlers(canvasId, null, false);
    const chartColors = colors.slice(0, data.labels.length);

    const chart = new Chart(el, {
      type: 'bar',
      data: {
        labels: data.labels,
        datasets: [{
          data: data.values,
          borderRadius: 4,
          maxBarThickness: horizontal ? 28 : 48,
          backgroundColor: chartColors,
          hoverBackgroundColor: chartColors.map(function (c) { return c; })
        }]
      },
      options: {
        indexAxis: horizontal ? 'y' : 'x',
        responsive: true,
        maintainAspectRatio: false,
        interaction: hover.interaction,
        onHover: hover.onHover,
        animation: reduceMotion ? false : {
          duration: 1000,
          easing: 'easeOutQuart',
          delay: function (ctx) {
            if (ctx.type !== 'data') return 0;
            return staggerDelay(delayIndex || 0) + ctx.dataIndex * 60;
          }
        },
        plugins: {
          legend: { display: false },
          tooltip: { enabled: false }
        },
        scales: {
          x: { grid: { color: palette.grid }, beginAtZero: true, ticks: { precision: 0 } },
          y: { grid: { color: palette.grid }, beginAtZero: true, ticks: { precision: 0 } }
        }
      }
    });
    wireChartLeave(chart, canvasId, null);
    return chart;
  }

  const doughnutCenterPlugin = {
    id: 'doughnutCenter',
    afterDraw: function (chart) {
      const meta = chart.getDatasetMeta(0);
      if (!meta || !meta.data.length) return;
      const { ctx } = chart;
      const values = chart.data.datasets[0].data || [];
      const total = sum(values);
      const doneIndex = (chart.data.labels || []).findIndex(function (l) {
        return String(l).toLowerCase() === 'done';
      });
      const done = doneIndex >= 0 ? Number(values[doneIndex]) || 0 : 0;
      const x = meta.data[0].x;
      const y = meta.data[0].y;

      ctx.save();
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillStyle = palette.textDark;
      ctx.font = '600 28px CircularStd, system-ui, sans-serif';
      ctx.fillText(String(total), x, y - 10);
      ctx.fillStyle = palette.text;
      ctx.font = '400 12px CircularStd, system-ui, sans-serif';
      ctx.fillText(pct(done, total) + ' done', x, y + 14);
      ctx.restore();
    }
  };

  function renderDoughnut(canvasId, data, delayIndex) {
    const el = document.getElementById(canvasId);
    if (!el || !data?.labels?.length) return null;

    const hover = makeHoverHandlers(canvasId, 'issues', true);

    const chart = new Chart(el, {
      type: 'doughnut',
      data: {
        labels: data.labels,
        datasets: [{
          data: data.values,
          backgroundColor: [palette.open, palette.done],
          hoverBackgroundColor: ['#0747a6', '#00875a'],
          borderWidth: 0,
          hoverOffset: reduceMotion ? 0 : 12
        }]
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        cutout: '62%',
        interaction: hover.interaction,
        onHover: hover.onHover,
        animation: reduceMotion ? false : {
          animateRotate: true,
          animateScale: true,
          duration: 1100,
          easing: 'easeOutCubic',
          delay: staggerDelay(delayIndex || 0)
        },
        plugins: {
          legend: {
            position: 'bottom',
            labels: { usePointStyle: true, pointStyle: 'circle', padding: 16, font: { size: 13 } }
          },
          tooltip: { enabled: false }
        }
      },
      plugins: [doughnutCenterPlugin]
    });
    wireChartLeave(chart, canvasId, 'issues');
    return chart;
  }

  function renderSegmentDoughnut(canvasId, data, colors, delayIndex, unitLabel) {
    const el = document.getElementById(canvasId);
    if (!el || !data?.labels?.length) return null;

    const hover = makeHoverHandlers(canvasId, unitLabel || null, true);
    const chartColors = colors.slice(0, data.labels.length);

    const chart = new Chart(el, {
      type: 'doughnut',
      data: {
        labels: data.labels,
        datasets: [{
          data: data.values,
          backgroundColor: chartColors,
          hoverBackgroundColor: chartColors,
          borderWidth: 0,
          hoverOffset: reduceMotion ? 0 : 10
        }]
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        cutout: '58%',
        interaction: hover.interaction,
        onHover: hover.onHover,
        animation: reduceMotion ? false : {
          animateRotate: true,
          animateScale: true,
          duration: 1000,
          easing: 'easeOutCubic',
          delay: staggerDelay(delayIndex || 0)
        },
        plugins: {
          legend: {
            position: 'bottom',
            labels: { usePointStyle: true, pointStyle: 'circle', padding: 14, font: { size: 12 } }
          },
          tooltip: { enabled: false }
        }
      }
    });
    wireChartLeave(chart, canvasId, unitLabel || null);
    return chart;
  }

  function renderLine(canvasId, data, delayIndex) {
    const el = document.getElementById(canvasId);
    if (!el || !data?.labels?.length) return null;

    const hover = makeHoverHandlers(canvasId, 'updates', false);

    const chart = new Chart(el, {
      type: 'line',
      data: {
        labels: data.labels,
        datasets: [{
          label: 'Updates',
          data: data.values,
          borderColor: palette.open,
          backgroundColor: 'rgba(0, 82, 204, 0.14)',
          fill: true,
          tension: 0.35,
          pointRadius: 4,
          pointHoverRadius: 6,
          pointBackgroundColor: palette.open,
          borderWidth: 2
        }]
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        interaction: hover.interaction,
        onHover: hover.onHover,
        animation: reduceMotion ? false : {
          duration: 900,
          easing: 'easeOutQuart',
          delay: staggerDelay(delayIndex || 0)
        },
        plugins: {
          legend: { display: false },
          tooltip: { enabled: false }
        },
        scales: {
          x: { grid: { display: false }, ticks: { color: palette.textDark, maxRotation: 0 } },
          y: { grid: { color: palette.grid }, beginAtZero: true, ticks: { precision: 0 } }
        }
      }
    });
    wireChartLeave(chart, canvasId, 'updates');
    return chart;
  }

  function renderStackedProjects(canvasId, data, delayIndex) {
    const el = document.getElementById(canvasId);
    if (!el || !data?.labels?.length) return null;

    const ui = attachDetailPanel(canvasId);
    const chart = new Chart(el, {
      type: 'bar',
      data: {
        labels: data.labels,
        datasets: [
          { label: 'Open', data: data.open, backgroundColor: palette.open, hoverBackgroundColor: '#0747a6', borderRadius: 4, maxBarThickness: 22 },
          { label: 'Done', data: data.done, backgroundColor: palette.done, hoverBackgroundColor: '#00875a', borderRadius: 4, maxBarThickness: 22 }
        ]
      },
      options: {
        indexAxis: 'y',
        responsive: true,
        maintainAspectRatio: false,
        interaction: { mode: 'index', axis: 'y', intersect: false },
        animation: reduceMotion ? false : {
          duration: 1000,
          easing: 'easeOutQuart',
          delay: function (ctx) {
            if (ctx.type !== 'data') return 0;
            return staggerDelay(delayIndex || 0) + ctx.dataIndex * 70;
          }
        },
        plugins: {
          legend: {
            position: 'bottom',
            labels: { usePointStyle: true, pointStyle: 'circle', padding: 16 }
          },
          tooltip: { enabled: false }
        },
        scales: {
          x: { stacked: true, grid: { color: palette.grid }, beginAtZero: true, ticks: { precision: 0 } },
          y: { stacked: true, grid: { display: false }, ticks: { color: palette.textDark } }
        },
        onHover: function (event, elements) {
          updateHoverUi(ui, event.chart, elements, event);
          const canvas = event.chart?.canvas;
          if (canvas) canvas.style.cursor = elements.length ? 'pointer' : 'default';
        }
      }
    });
    wireChartLeave(chart, canvasId, null);
    return chart;
  }

  function animateCountUp(el) {
    const target = Number(el.getAttribute('data-count'));
    if (!Number.isFinite(target)) return;
    if (reduceMotion) {
      el.textContent = String(target);
      return;
    }
    const duration = 900;
    const start = performance.now();
    function frame(now) {
      const t = Math.min(1, (now - start) / duration);
      el.textContent = String(Math.round(target * (1 - Math.pow(1 - t, 3))));
      if (t < 1) requestAnimationFrame(frame);
    }
    requestAnimationFrame(frame);
  }

  function markInteractive(card, delayMs) {
    card.style.setProperty('--dash-delay', delayMs + 'ms');
    card.classList.add('is-ready');
    function settle() {
      card.classList.add('is-settled');
      card.removeEventListener('animationend', settle);
    }
    card.addEventListener('animationend', settle);
    if (reduceMotion) card.classList.add('is-settled');
  }

  function initMetricInteractions() {
    document.querySelectorAll('.dashboard-metric-value[data-count]').forEach(animateCountUp);
    document.querySelectorAll('.dashboard-metric').forEach(function (card, index) {
      markInteractive(card, staggerDelay(index));
    });
    document.querySelectorAll('.dashboard-chart-card, .dashboard-recent-card').forEach(function (card, index) {
      markInteractive(card, staggerDelay(index + 2));
    });
  }

  function parseJson(id) {
    const node = document.getElementById(id);
    if (!node) return null;
    try {
      return JSON.parse(node.textContent || '{}');
    } catch {
      return null;
    }
  }

  function boot() {
    initMetricInteractions();

    const statusColors = [palette.backlog, palette.inProgress, palette.inReview, palette.done];
    const priorityColors = [palette.low, palette.medium, palette.high];
    const roleColors = [palette.primary, palette.inProgress, palette.inReview, palette.done, palette.medium];
    const typeColors = ['#6554c0', '#0052cc', '#36b37e', '#de350b'];
    const projectColors = ['#0747a6', '#0052cc', '#36b37e', '#6554c0', '#ffab00', '#de350b', '#97a0af', '#00875a'];
    const dueColors = ['#ffab00', '#de350b', '#36b37e', '#97a0af'];
    const assigneeColors = [palette.primary, palette.inProgress, palette.inReview, palette.done, palette.medium, '#00875a', '#6554c0', '#97a0af'];

    const usersByRole = parseJson('dash-data-users-by-role');
    const openDone = parseJson('dash-data-open-done');
    const status = parseJson('dash-data-status');
    const priority = parseJson('dash-data-priority');
    const issueType = parseJson('dash-data-issue-type');
    const projectShare = parseJson('dash-data-project-share');
    const assigneeOpen = parseJson('dash-data-assignee-open');
    const activity = parseJson('dash-data-activity');
    const projects = parseJson('dash-data-projects');
    const myStatus = parseJson('dash-data-my-status');
    const myPriority = parseJson('dash-data-my-priority');
    const myOpenDone = parseJson('dash-data-my-open-done');
    const myIssueType = parseJson('dash-data-my-issue-type');
    const myDue = parseJson('dash-data-my-due');
    const myProject = parseJson('dash-data-my-project');
    const myActivity = parseJson('dash-data-my-activity');
    const orgsByStatus = parseJson('dash-data-orgs-by-status');
    const featureAdoption = parseJson('dash-data-feature-adoption');
    const newOrgs = parseJson('dash-data-new-orgs');
    const signupPulse = parseJson('dash-data-signup-pulse');

    if (usersByRole?.labels?.length) renderBar('chart-users-by-role', usersByRole, roleColors, false, 0);
    if (openDone?.labels?.length) renderDoughnut('chart-open-done', openDone, 1);
    if (status?.labels?.length) renderBar('chart-status', status, statusColors, false, 2);
    if (priority?.labels?.length) renderBar('chart-priority', priority, priorityColors, false, 3);
    if (issueType?.labels?.length) renderSegmentDoughnut('chart-issue-type', issueType, typeColors, 4, 'issues');
    if (projectShare?.labels?.length) renderSegmentDoughnut('chart-project-share', projectShare, projectColors, 5, 'issues');
    if (assigneeOpen?.labels?.length) renderBar('chart-assignee-open', assigneeOpen, assigneeColors, true, 6);
    if (activity?.labels?.length) renderLine('chart-activity', activity, 7);
    if (projects?.labels?.length) renderStackedProjects('chart-projects', projects, 8);
    if (myStatus?.labels?.length) renderBar('chart-my-status', myStatus, statusColors, false, 1);
    if (myPriority?.labels?.length) renderBar('chart-my-priority', myPriority, priorityColors, false, 2);
    if (myOpenDone?.labels?.length) renderDoughnut('chart-my-open-done', myOpenDone, 3);
    if (myIssueType?.labels?.length) renderSegmentDoughnut('chart-my-issue-type', myIssueType, typeColors, 4, 'issues');
    if (myDue?.labels?.length) renderSegmentDoughnut('chart-my-due', myDue, dueColors, 5);
    if (myProject?.labels?.length) renderBar('chart-my-project', myProject, projectColors, true, 6);
    if (myActivity?.labels?.length) renderLine('chart-my-activity', myActivity, 7);
    if (orgsByStatus?.labels?.length) renderSegmentDoughnut('chart-orgs-by-status', orgsByStatus, roleColors, 0, 'orgs');
    if (signupPulse?.labels?.length) renderBar('chart-signup-pulse', signupPulse, projectColors, false, 1);
    if (newOrgs?.labels?.length) renderLine('chart-new-orgs', newOrgs, 2);
    if (featureAdoption?.labels?.length) renderBar('chart-feature-adoption', featureAdoption, projectColors, true, 3);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
