// Modais "Histórico" (de um usuário) e "Auditoria" (geral), só leitura.
// Todo texto vindo do servidor entra por textContent: observações e erros podem conter HTML.
(function () {
    const byId = id => document.getElementById(id);

    function el(tag, className, text) {
        const node = document.createElement(tag);
        node.className = className;
        if (text !== undefined) node.textContent = text;
        return node;
    }

    function registro(item, comUsuario) {
        const linha = el('div', 'audit-item' + (item.sucesso ? '' : ' audit-falha'));

        const topo = el('div', 'audit-topo');
        topo.appendChild(el('span', 'audit-quando', item.quando));
        topo.appendChild(el('span', 'audit-acao', item.acao));
        if (comUsuario) topo.appendChild(el('span', 'audit-usuario', item.usuario));
        linha.appendChild(topo);

        const autor = el('div', 'audit-autor', 'por ' + item.autor + ' (' + item.origem + ')');
        if (item.emailAutor) autor.title = item.emailAutor;
        linha.appendChild(autor);

        if (item.detalhe) linha.appendChild(el('div', 'audit-detalhe', item.detalhe));
        return linha;
    }

    async function buscar(url) {
        const res = await fetch(url);
        if (res.ok) return res.json();
        const corpo = await res.json().catch(() => null);
        throw new Error((corpo && corpo.erro) || 'Erro ao carregar a auditoria.');
    }

    // Busca e desenha uma lista. Só a última busca vale: respostas atrasadas são descartadas.
    function criarLista(container, comUsuario, textoVazio) {
        let ultima = 0;

        return async function carregar(url) {
            const atual = ++ultima;
            container.replaceChildren(el('div', 'loading-text', 'Carregando...'));

            try {
                const dados = await buscar(url);
                if (atual !== ultima) return null;
                container.replaceChildren(...(dados.itens.length
                    ? dados.itens.map(i => registro(i, comUsuario))
                    : [el('div', 'empty-text', textoVazio)]));
                container.scrollTop = 0;
                return dados;
            } catch (e) {
                if (atual !== ultima) return null;
                const texto = e instanceof TypeError ? 'Erro ao carregar a auditoria.' : e.message;
                container.replaceChildren(el('div', 'empty-text', texto));
                return null;
            }
        };
    }

    function ligarModal(modal, botaoFechar) {
        const fechar = () => modal.classList.add('hidden');
        botaoFechar.addEventListener('click', fechar);
        document.addEventListener('keydown', e => {
            if (e.key === 'Escape' && !e.defaultPrevented) fechar();
        });
    }

    // ── Histórico de um usuário ──
    const historicoModal = byId('historicoModal');
    const carregarHistorico = criarLista(byId('historicoLista'), false,
        'Nenhuma operação registrada desde que a auditoria foi ligada.');
    ligarModal(historicoModal, byId('closeHistoricoBtn'));

    document.querySelectorAll('.historico-btn').forEach(btn => btn.addEventListener('click', () => {
        byId('historicoEmail').textContent = btn.dataset.email;
        historicoModal.classList.remove('hidden');
        carregarHistorico('/api/auditoria/historico?email=' + encodeURIComponent(btn.dataset.email));
    }));

    // ── Auditoria geral ──
    const auditoriaModal = byId('auditoriaModal');
    const de = byId('auditDe'), ate = byId('auditAte'), acao = byId('auditAcao'),
        resultado = byId('auditResultado'), busca = byId('auditBusca');
    const anterior = byId('auditAnterior'), proxima = byId('auditProxima'), resumo = byId('auditResumo');
    const carregarAuditoria = criarLista(byId('auditoriaLista'), true, 'Nenhuma operação encontrada com esses filtros.');
    let pagina = 1;
    let espera;
    ligarModal(auditoriaModal, byId('closeAuditoriaBtn'));

    function diasAtras(dias) {
        const d = new Date();
        d.setDate(d.getDate() - dias);
        return [d.getFullYear(), String(d.getMonth() + 1).padStart(2, '0'), String(d.getDate()).padStart(2, '0')].join('-');
    }

    async function listar(novaPagina) {
        clearTimeout(espera);
        pagina = novaPagina;
        if (!de.value && !ate.value) de.value = diasAtras(30); // deixa visível o período usado pelo servidor

        const params = new URLSearchParams({ pagina: String(pagina) });
        Object.entries({ de: de.value, ate: ate.value, acao: acao.value, resultado: resultado.value, busca: busca.value.trim() })
            .forEach(([chave, valor]) => { if (valor) params.set(chave, valor); });

        anterior.disabled = proxima.disabled = true;
        resumo.textContent = '';
        const dados = await carregarAuditoria('/api/auditoria?' + params);
        if (!dados) return; // falhou ou foi substituída por outra busca

        const paginas = Math.max(1, Math.ceil(dados.total / dados.porPagina));
        anterior.disabled = pagina <= 1;
        proxima.disabled = pagina >= paginas;
        resumo.textContent = dados.total + (dados.total === 1 ? ' operação' : ' operações') + ' · página ' + pagina + ' de ' + paginas;
    }

    byId('auditoriaBtn').addEventListener('click', () => {
        auditoriaModal.classList.remove('hidden');
        listar(1);
    });
    [de, ate, acao, resultado].forEach(campo => campo.addEventListener('change', () => listar(1)));
    busca.addEventListener('input', () => {
        clearTimeout(espera);
        espera = setTimeout(() => listar(1), 300);
    });
    anterior.addEventListener('click', () => listar(pagina - 1));
    proxima.addEventListener('click', () => listar(pagina + 1));
})();
