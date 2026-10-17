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

    // Required only while another field has a given value (Specialty is required when Role is Trainer).
    // Hidden fields are skipped by jQuery Validate, which covers the case where Specialty is not shown.
    $.validator.addMethod("requiredwhen", function (value, element, params) {
        if ($("#" + params.other).val() !== params.value) {
            return true;
        }
        return $.trim(value).length > 0;
    });
    $.validator.unobtrusive.adapters.add("requiredwhen", ["other", "value"], function (options) {
        options.rules["requiredwhen"] = { other: options.params.other, value: options.params.value };
        options.messages["requiredwhen"] = options.message;
    });
}(jQuery));
