define(['baseView', 'emby-scroller', 'emby-input', 'emby-button'], function (BaseView) {
    'use strict';

    var pluginId = '2b7b1dc2-17ad-4c00-9fd7-ce9b5b1c4628';

    function View(view) {
        BaseView.apply(this, arguments);
        var input = view.querySelector('#embyPrismToken');
        var save = view.querySelector('[type="submit"]');
        var remove = view.querySelector('.removeToken');
        var status = view.querySelector('.tokenStatus');

        function showState(hasToken) {
            input.value = '';
            remove.hidden = !hasToken;
            input.placeholder = hasToken ? 'Enter a replacement token' : '';
            status.textContent = hasToken ? 'A token is saved.' : 'No token is saved.';
        }

        async function update(token) {
            save.disabled = remove.disabled = true;
            try {
                await ApiClient.updatePluginConfiguration(pluginId, { NewToken: token });
                showState(Boolean(token));
            } catch (error) {
                status.textContent = 'Could not save the change. Check your Emby connection and try again.';
            } finally {
                save.disabled = remove.disabled = false;
            }
        }

        view.querySelector('form').addEventListener('submit', function (event) {
            event.preventDefault();
            var token = input.value.trim();
            if (!token || /\s/.test(token)) {
                status.textContent = 'Paste the API Read Access Token as a single value.';
                return;
            }
            update(token);
        });
        remove.addEventListener('click', function () { update(''); });
        this.loadSettings = async function () {
            save.disabled = remove.disabled = true;
            try {
                var config = await ApiClient.getPluginConfiguration(pluginId);
                showState(config.HasToken);
            } catch (error) {
                status.textContent = 'Could not load settings. Reopen this page to try again.';
                return;
            }
            save.disabled = remove.disabled = false;
        };
    }

    View.prototype = Object.create(BaseView.prototype);
    View.prototype.constructor = View;
    View.prototype.onResume = function () {
        BaseView.prototype.onResume.apply(this, arguments);
        return this.loadSettings();
    };
    return View;
});
