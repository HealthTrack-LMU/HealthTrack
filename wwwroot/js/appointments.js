// Appointments page: the Upcoming and Past tabs, and the Cancel, Reject and provider Cancel dialogs.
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
// The Reject and provider Cancel buttons do the same for their shared dialogs.
document.querySelectorAll('[data-reject-id]').forEach(function (button) {
    button.addEventListener('click', function () {
        document.getElementById('reject-id').value = button.getAttribute('data-reject-id');
    });
});

document.querySelectorAll('[data-provider-cancel-id]').forEach(function (button) {
    button.addEventListener('click', function () {
        document.getElementById('provider-cancel-id').value = button.getAttribute('data-provider-cancel-id');
    });
});
