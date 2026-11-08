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
        // ASP.NET adds a hidden __Invariant input per number field whose value names the field; keep it in step.
        row.querySelectorAll('input[name="__Invariant"]').forEach(function (el) {
            el.value = el.value.replace(/Items\[\d+\]/, 'Items[' + i + ']');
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
    htReparseValidation(container);
}

// Rebuilds the browser-side validation of the form after rows were added, removed or renumbered,
// so new rows are checked like the saved ones (the server still checks everything again).
function htReparseValidation(container) {
    var form = container.closest('form');
    if (!form || !window.jQuery || !jQuery.validator || !jQuery.validator.unobtrusive) { return; }
    jQuery(form).removeData('validator').removeData('unobtrusiveValidation');
    jQuery.validator.unobtrusive.parse(form);
}

// "Remove" button: delete that row, but always keep at least one row.
document.addEventListener('click', function (e) {
    var button = e.target.closest('[data-remove-row]');
    if (!button) { return; }
    var container = button.closest('[data-rows]');
    if (container.querySelectorAll('.item-row').length <= 1) { return; }
    button.closest('.item-row').remove();
    htReindexRows(container);
    htReparseValidation(container);
});

// Renumber once more just before the form is sent, to be safe.
document.addEventListener('submit', function (e) {
    var container = e.target.querySelector('[data-rows]');
    if (container) { htReindexRows(container); }
});

// 3) Workout plan rows: an exercise needs reps or a duration. The same message as the server
// ("Enter reps or a duration for this exercise.") is shown in the row's own message span and the submit is stopped.
// The server stays authoritative; this only saves a round trip.
document.addEventListener('submit', function (e) {
    var missing = false;
    e.target.querySelectorAll('[data-rows] .item-row').forEach(function (row) {
        var message = row.querySelector('[data-row-error]');
        var reps = row.querySelector('[name$=".Reps"]');
        var minutes = row.querySelector('[name$=".DurationMinutes"]');
        if (!message || !reps || !minutes) { return; }   // not a workout row
        var empty = reps.value.trim() === '' && minutes.value.trim() === '';
        message.textContent = empty ? 'Enter reps or a duration for this exercise.' : '';
        message.classList.toggle('field-validation-error', empty);
        message.classList.toggle('field-validation-valid', !empty);
        missing = missing || empty;
    });
    if (missing) { e.preventDefault(); }
});
