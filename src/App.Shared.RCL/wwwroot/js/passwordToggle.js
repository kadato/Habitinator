// Show and hide toggle for the auth password fields. Delegated so it works on the
// static login and register pages, where no Blazor runtime is loaded.
(function () {
    function toggle(button) {
        var input = document.getElementById(button.getAttribute('aria-controls'));
        if (!input) {
            return;
        }

        var show = input.type === 'password';
        input.type = show ? 'text' : 'password';
        button.setAttribute('aria-pressed', show ? 'true' : 'false');

        var label = show ? button.getAttribute('data-label-hide') : button.getAttribute('data-label-show');
        if (label) {
            button.setAttribute('aria-label', label);
        }
    }

    document.addEventListener('click', function (event) {
        var button = event.target instanceof Element
            ? event.target.closest('[data-password-toggle]')
            : null;
        if (button) {
            toggle(button);
        }
    });
})();
