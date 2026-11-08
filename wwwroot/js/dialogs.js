// Opens and closes popup <dialog> boxes.
// A button with data-dialog-open="id" opens it, data-dialog-close closes it.
document.addEventListener('click', function (e) {
    var openBtn = e.target.closest('[data-dialog-open]');
    if (openBtn) {
        var box = document.getElementById(openBtn.dataset.dialogOpen);
        if (box) box.showModal();
        return;
    }
    var closeBtn = e.target.closest('[data-dialog-close]');
    if (closeBtn) {
        closeBtn.closest('dialog').close();
        return;
    }
    // Clicking the dark area outside the box also closes it.
    if (e.target.tagName === 'DIALOG') e.target.close();
});