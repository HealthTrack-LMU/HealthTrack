// Appointments page: the Upcoming and Past tabs, and the Cancel confirmation dialog.
document.querySelectorAll('[data-apt-tab]').forEach(function (tab) {
    tab.addEventListener('click', function () {
        var name = tab.getAttribute('data-apt-tab');
        document.querySelectorAll('[data-apt-tab]').forEach(function (t) {
            t.classList.toggle('active', t === tab);
        });
        document.querySelectorAll('[data-apt-panel]').forEach(function (p) {
            p.hidden = p.getAttribute('data-apt-panel') !== name;
        });
    });
});

// A Cancel button puts its appointment id into the dialog's form. dialogs.js opens the dialog.
document.querySelectorAll('[data-cancel-id]').forEach(function (button) {
    button.addEventListener('click', function () {
        document.getElementById('cancel-id').value = button.getAttribute('data-cancel-id');
    });
});