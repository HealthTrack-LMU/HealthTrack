// Client dashboard: draws the 30-day weight line chart from the same-origin JSON feed named in data-weight-url
// (REQ-FUNC-2.6). Chart.js is loaded from /lib before this file; nothing here talks to another host.
// Messages are plain text in the page; this script only toggles them and never writes markup.
(function () {
    'use strict';

    var root = document.getElementById('client-dashboard');
    var canvas = document.getElementById('weight-chart');
    if (!root || !canvas || typeof Chart === 'undefined') {
        return;
    }

    var empty = document.getElementById('weight-empty');
    var error = document.getElementById('weight-error');
    var box = canvas.parentElement;

    // One of: the chart, the empty message (its link is in the page), or the error message.
    function show(state) {
        box.hidden = state !== 'chart';
        empty.hidden = state !== 'empty';
        error.hidden = state !== 'error';
    }

    function accent() {
        var value = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim();
        return value || '#049C8C';
    }

    fetch(root.dataset.weightUrl, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' })
        .then(function (response) {
            if (!response.ok) {
                throw new Error('HTTP ' + response.status);
            }
            return response.json();
        })
        .then(function (data) {
            if (!data.labels || data.labels.length === 0) {
                show('empty');
                return;
            }

            show('chart');
            new Chart(canvas.getContext('2d'), {
                type: 'line',
                data: {
                    labels: data.labels,
                    datasets: [{ label: 'Weight (kg)', data: data.weights, borderColor: accent(), backgroundColor: accent(), tension: 0.2, pointRadius: 3 }]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: { legend: { display: false } },
                    scales: { y: { title: { display: true, text: 'kg' } } }
                }
            });

            var last = data.weights.length - 1;
            canvas.setAttribute('aria-label',
                'Weight over the last 30 days: ' + data.weights[0] + ' kg on ' + data.labels[0] +
                ' to ' + data.weights[last] + ' kg on ' + data.labels[last] + '.');
        })
        .catch(function () {
            show('error');
        });
})();
