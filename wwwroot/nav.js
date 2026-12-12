(function () {
    function closeAll(except) {
        document.querySelectorAll('details.nav-drop[open]').forEach(function (d) {
            if (d !== except) d.removeAttribute('open');
        });
    }
    document.addEventListener('click', function (e) {
        var drop = e.target.closest && e.target.closest('details.nav-drop');
        closeAll(drop);
        // после перехода по ссылке из меню закрываем его
        if (drop && e.target.closest('.nav-menu a')) drop.removeAttribute('open');
    });
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape') closeAll(null);
    });
})();
