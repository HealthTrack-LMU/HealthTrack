// Client progress page: draws the three charts from the JSON endpoints named in data- attributes (REQ-FUNC-7.1 to 7.3).
// Chart.js is loaded from /lib before this file. Nothing here talks to another host.
(function () {
    'use strict';

    var root = document.getElementById('progress-page');
    if (!root || typeof Chart === 'undefined') {
        return;
    }

    var charts = {};

    function css(name, fallback) {
        var value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
        return value || fallback;
    }

    var colors = {
        accent: css('--accent', '#049C8C'),
        info: css('--info', '#2E6FE0'),
        danger: css('--danger', '#D8434B'),
        text: css('--text-muted', '#5B6B84')
    };

    function el(id) { return document.getElementById(id); }

    function getJson(url) {
        return fetch(url, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' })
            .then(function (response) {
                if (!response.ok) {
                    throw new Error('HTTP ' + response.status);
                }
                return response.json();
            });
    }

    // Shows one of: the chart, an empty message, or an error message. Names are the id prefixes used in the view.
    function show(name, state, message) {
        var canvas = el(name + '-chart');
        var box = canvas.parentElement;
        box.hidden = state !== 'chart';
        var empty = el(name + '-empty');
        var error = el(name + '-error');
        if (empty) {
            empty.hidden = state !== 'empty';
            if (state === 'empty' && message) { empty.textContent = message; }
        }
        error.hidden = state !== 'error';
        if (state === 'error') { error.textContent = message; }
    }

    function draw(name, config) {
        if (charts[name]) {
            charts[name].data = config.data;
            charts[name].options = config.options;
            charts[name].update();
            return;
        }
        charts[name] = new Chart(el(name + '-chart').getContext('2d'), config);
    }

    function last(values) { return values[values.length - 1]; }

    var failed = 'This chart could not be loaded. Please refresh the page and try again.';

    // ----- Weight and BMI (range toggle) -----
    var buttons = root.querySelectorAll('.range-toggle button');
    var requestId = 0;

    function loadWeight(days) {
        var current = ++requestId;
        getJson(root.dataset.weightUrl + '?days=' + days).then(function (res) {
            if (current !== requestId) { return; }
            if (res.labels.length === 0) {
                show('weight', 'empty', 'No measurements in the last ' + days + ' days.');
                return;
            }
            show('weight', 'chart');
            draw('weight', {
                type: 'line',
                data: {
                    labels: res.labels,
                    datasets: [
                        { label: 'Weight (kg)', data: res.weights, yAxisID: 'y', borderColor: colors.accent, backgroundColor: colors.accent, tension: 0.2, pointRadius: 3 },
                        { label: 'BMI', data: res.bmis, yAxisID: 'y1', borderColor: colors.info, backgroundColor: colors.info, borderDash: [5, 4], tension: 0.2, pointRadius: 2 }
                    ]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    interaction: { mode: 'index', intersect: false },
                    scales: {
                        y: { position: 'left', title: { display: true, text: 'kg' } },
                        y1: { position: 'right', title: { display: true, text: 'BMI' }, grid: { drawOnChartArea: false } }
                    },
                    plugins: {
                        tooltip: {
                            callbacks: {
                                afterLabel: function (item) {
                                    return item.datasetIndex === 1 ? 'Category: ' + res.categories[item.dataIndex] : '';
                                }
                            }
                        }
                    }
                }
            });
            el('weight-chart').setAttribute('aria-label',
                'Weight and BMI over the last ' + days + ' days. Latest: ' + last(res.weights) + ' kg, BMI ' + last(res.bmis) + ' (' + last(res.categories) + ').');
        }).catch(function () {
            if (current === requestId) { show('weight', 'error', failed); }
        });
    }

    function select(days) {
        buttons.forEach(function (b) { b.setAttribute('aria-pressed', b.dataset.range === String(days) ? 'true' : 'false'); });
        loadWeight(days);
    }

    buttons.forEach(function (b) {
        b.addEventListener('click', function () { select(parseInt(b.dataset.range, 10)); });
    });

    // ----- Calories burned per week -----
    function loadWeekly() {
        getJson(root.dataset.weeklyUrl).then(function (res) {
            if (res.labels.length === 0) {
                show('weekly', 'empty');
                return;
            }
            show('weekly', 'chart');
            draw('weekly', {
                type: 'bar',
                data: { labels: res.labels, datasets: [{ label: 'Calories burned (kcal)', data: res.data, backgroundColor: colors.accent }] },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    scales: { x: { title: { display: true, text: 'Week starting' } }, y: { beginAtZero: true } }
                }
            });
            el('weekly-chart').setAttribute('aria-label',
                'Calories burned per week. Latest week starting ' + last(res.labels) + ': ' + last(res.data) + ' kcal.');
        }).catch(function () { show('weekly', 'error', failed); });
    }

    // ----- Calories consumed per day vs target -----
    function loadDaily() {
        getJson(root.dataset.dailyUrl).then(function (res) {
            if (res.labels.length === 0) {
                show('daily', 'empty');
                el('daily-note').hidden = true;
                return;
            }
            show('daily', 'chart');
            var noTarget = res.target.every(function (t) { return t === null; });
            el('daily-note').hidden = !noTarget;
            draw('daily', {
                type: 'bar',
                data: {
                    labels: res.labels,
                    datasets: [
                        { type: 'bar', label: 'Consumed (kcal)', data: res.consumed, backgroundColor: colors.danger },
                        { type: 'line', label: 'Target (kcal)', data: res.target, borderColor: colors.text, backgroundColor: colors.text, borderDash: [5, 4], pointRadius: 2, spanGaps: false }
                    ]
                },
                options: { responsive: true, maintainAspectRatio: false, scales: { y: { beginAtZero: true } } }
            });
            var targetText = last(res.target) === null ? 'no target' : 'target ' + last(res.target) + ' kcal';
            el('daily-chart').setAttribute('aria-label',
                'Calories consumed per day against the diet target. Latest day ' + last(res.labels) + ': ' + last(res.consumed) + ' kcal, ' + targetText + '.');
        }).catch(function () { show('daily', 'error', failed); });
    }

    select(parseInt(root.dataset.defaultRange, 10) || 30);
    loadWeekly();
    loadDaily();
})();
