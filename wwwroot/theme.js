// Тема оформления: тёмная или светлая. Запускается в <head>, чтобы страница не мигала при загрузке.
(function () {
    var KEY = 'theme';

    function stored() {
        try { return localStorage.getItem(KEY); } catch (e) { return null; }
    }

    function systemTheme() {
        return window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
    }

    function current() {
        var s = stored();
        return s === 'light' || s === 'dark' ? s : systemTheme();
    }

    function apply(theme) {
        document.documentElement.setAttribute('data-theme', theme);
        var meta = document.querySelector('meta[name="theme-color"]');
        if (meta) meta.setAttribute('content', theme === 'light' ? '#f4efe4' : '#12201b');
    }

    apply(current());

    // Кнопка в шапке; обработчик на документе работает и после переходов между страницами
    document.addEventListener('click', function (e) {
        var button = e.target.closest && e.target.closest('[data-theme-toggle]');
        if (!button) return;
        var next = document.documentElement.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
        try { localStorage.setItem(KEY, next); } catch (err) { /* хранилище недоступно: тема сменится до перезагрузки */ }
        apply(next);
    });

    // Пока пользователь сам не выбрал тему, следуем системной настройке
    if (window.matchMedia) {
        window.matchMedia('(prefers-color-scheme: light)').addEventListener('change', function () {
            if (!stored()) apply(systemTheme());
        });
    }
})();
