// Client-side adapters for the server attributes NotInFuture and MustBeTrue (the server stays authoritative).
(function ($) {
    "use strict";

    $.validator.addMethod("notinfuture", function (value) {
        if (!value) {
            return true;
        }
        var today = new Date();
        var todayText = today.getFullYear() + "-" + ("0" + (today.getMonth() + 1)).slice(-2) + "-" + ("0" + today.getDate()).slice(-2);
        return value <= todayText; // yyyy-MM-dd strings compare correctly.
    });
    $.validator.unobtrusive.adapters.addBool("notinfuture");

    $.validator.addMethod("mustbetrue", function (value, element) {
        return element.checked;
    });
    $.validator.unobtrusive.adapters.addBool("mustbetrue");
}(jQuery));
