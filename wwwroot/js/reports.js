// Report charts (REQ-FUNC-7.5, 7.6). All data comes from the data-chart attribute written by the server; this file never calls the server.
// Chart.js is loaded from /lib before this file. The tables on the page carry the same figures, so a missing Chart.js only hides the charts.
(function () {
    'use strict';

    var boxes = document.querySelectorAll('.chart-box[data-chart]');
    if (boxes.length === 0) {
        return;
    }

    if (typeof Chart === 'undefined') {
        boxes.forEach(function (box) { box.hidden = true; });
        return;
    }

    function css(name, fallback) {
        var value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
        return value || fallback;
    }

    var colors = {
        accent: css('--accent', '#049C8C'),
        info: css('--info', '#2E6FE0'),
        text: css('--text-muted', '#5B6B84')
    };

    var integerTicks = { precision: 0, stepSize: 1 };

    function sum(values) {
        return values.reduce(function (a, b) { return a + b; }, 0);
    }

    // One horizontal bar chart: labels on the left, whole-number counts along the bottom.
    function horizontalBars(canvas, data, label) {
        new Chart(canvas.getContext('2d'), {
            type: 'bar',
            data: { labels: data.labels, datasets: [{ label: label, data: data.values, backgroundColor: colors.accent }] },
            options: {
                indexAxis: 'y',
                responsive: true,
                maintainAspectRatio: false,
                plugins: { legend: { display: false } },
                scales: { x: { beginAtZero: true, ticks: integerTicks } }
            }
        });
    }

    var builders = {
        'routines': function (canvas, data) {
            horizontalBars(canvas, data, 'Times logged');
            canvas.setAttribute('aria-label',
                'Most logged exercises. ' + data.labels.length + ' exercises, top: ' + data.labels[0] + ' with ' + data.values[0] + ' logs.');
        },

        'engagement-trainers': function (canvas, data) {
            horizontalBars(canvas, data, 'Appointments');
            canvas.setAttribute('aria-label',
                'Appointments per trainer. ' + data.labels.length + ' trainers, ' + sum(data.values) + ' appointments in total.');
        },

        'engagement-weekly': function (canvas, data) {
            new Chart(canvas.getContext('2d'), {
                type: 'bar',
                data: {
                    labels: data.labels,
                    datasets: [
                        { type: 'bar', label: 'Active users', data: data.activeUsers, yAxisID: 'y', backgroundColor: colors.accent },
                        { type: 'line', label: 'Avg. logs per active client', data: data.averageLogs, yAxisID: 'y1', borderColor: colors.info, backgroundColor: colors.info, tension: 0.2, pointRadius: 3 }
                    ]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    interaction: { mode: 'index', intersect: false },
                    scales: {
                        y: { beginAtZero: true, position: 'left', ticks: integerTicks, title: { display: true, text: 'Active users' } },
                        y1: { beginAtZero: true, position: 'right', grid: { drawOnChartArea: false }, title: { display: true, text: 'Logs per client' } }
                    }
                }
            });
            var last = data.labels.length - 1;
            canvas.setAttribute('aria-label',
                'Weekly activity over ' + data.labels.length + ' weeks. Latest week starting ' + data.labels[last] + ': ' +
                data.activeUsers[last] + ' active users, ' + data.averageLogs[last] + ' logs per active client.');
        }
    };

    boxes.forEach(function (box) {
        var build = builders[box.dataset.kind];
        var canvas = box.querySelector('canvas');
        try {
            build(canvas, JSON.parse(box.dataset.chart));
        } catch (e) {
            box.hidden = true;
        }
    });
})();
