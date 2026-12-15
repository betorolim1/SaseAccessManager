// Botão "×" para limpar campos de busca. Uso: <input data-clearable ...> (precisa de placeholder).
// Limpar dispara o evento "input", então os filtros de cada página reagem como se o usuário tivesse apagado.
// Esc também limpa (e não fecha o modal quando há texto).
(function () {
    document.querySelectorAll('input[data-clearable]').forEach(function (input) {
        var wrap = document.createElement('span');
        wrap.className = 'clearable';
        input.parentNode.insertBefore(wrap, input);
        wrap.appendChild(input);

        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'clear-btn';
        btn.title = 'Limpar';
        btn.setAttribute('aria-label', 'Limpar');
        btn.textContent = '×';
        wrap.appendChild(btn);

        btn.addEventListener('click', function () {
            input.value = '';
            input.dispatchEvent(new Event('input', { bubbles: true }));
            input.focus();
        });

        input.addEventListener('keydown', function (e) {
            if (e.key === 'Escape' && input.value) {
                e.preventDefault();
                e.stopPropagation();
                btn.click();
            }
        });
    });
})();
