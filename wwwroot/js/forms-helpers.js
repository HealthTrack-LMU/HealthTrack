// Helpers for the plan, log and appointment pages (Components 5 and 6).
// This is a separate file, so it never clashes with the teammates' site.js.

// 1) Confirm pop-up: a form with data-confirm="..." asks "OK or Cancel?" before it is sent.
document.addEventListener('submit', function (e) {
    var message = e.target && e.target.dataset ? e.target.dataset.confirm : null;
    if (message && !window.confirm(message)) {
        e.preventDefault();   // user pressed Cancel, so do not send the form
    }
});

// 2) Exercise rows in the plan form.
// The rows are named Items[0].Field, Items[1].Field ... After adding or removing a row
// we renumber them, so the server receives an unbroken list 0, 1, 2 ...
function htReindexRows(container) {
    container.querySelectorAll('.item-row').forEach(function (row, i) {
        row.querySelectorAll('[name]').forEach(function (el) {
            el.name = el.name.replace(/Items\[\d+\]/, 'Items[' + i + ']');
            if (el.id) { el.id = el.id.replace(/Items_\d+__/, 'Items_' + i + '__'); }
        });
        row.querySelectorAll('[data-valmsg-for]').forEach(function (el) {
            el.setAttribute('data-valmsg-for', el.getAttribute('data-valmsg-for').replace(/Items\[\d+\]/, 'Items[' + i + ']'));
        });
    });
}

// "Add exercise" button: copy the hidden <template> as a new row, then renumber.
function htAddRow(containerId, templateId) {
    var container = document.getElementById(containerId);
    var template = document.getElementById(templateId);
    container.appendChild(template.content.firstElementChild.cloneNode(true));
    htReindexRows(container);
}

// "Remove" button: delete that row, but always keep at least one row.
document.addEventListener('click', function (e) {
    var button = e.target.closest('[data-remove-row]');
    if (!button) { return; }
    var container = button.closest('[data-rows]');
    if (container.querySelectorAll('.item-row').length <= 1) { return; }
    button.closest('.item-row').remove();
    htReindexRows(container);
});

// Renumber once more just before the form is sent, to be safe.
document.addEventListener('submit', function (e) {
    var container = e.target.querySelector('[data-rows]');
    if (container) { htReindexRows(container); }
});