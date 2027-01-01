using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using ControlePTZ.Motor.Usb;

namespace ControlePTZ.Nucleo
{
    /// <summary>
    /// Fala com o OBS deste computador pelo servidor WebSocket que já vem nele.
    /// Parar a imagem é pôr na câmera o "Atraso de vídeo (Async)", um filtro do próprio OBS: enquanto o atraso não se completa, ela fica
    /// no último quadro. Tirar o filtro devolve o ao vivo na hora. Cobrir é trocar a cena do ar, com a transição que a equipe usa.
    /// </summary>
    public sealed class ClienteObs : IObs, IDisposable
    {
        private const string Filtro = "Controle PTZ (segura a imagem)", TipoDoFiltro = "async_delay_filter", TipoDaCamera = "dshow_input";
        /// <summary>Quanto a imagem aguenta parada sem ninguém renovar. Se este programa morrer no meio, ela volta a andar sozinha depois disso.</summary>
        private const int Atraso = 2500;
        /// <summary>
        /// Enquanto espera o atraso, o OBS guarda na memória os quadros que chegam, perto de 250 MB por segundo em 1080p a 60 quadros.
        /// Renovar o ajuste do filtro joga esses quadros fora e recomeça a conta, com a imagem ainda parada.
        /// </summary>
        private const int EntreRenovacoes = 250;
        private const int Certo = 100, Carregando = 207, JaExiste = 601, SenhaErrada = 4009, Expulso = 4011;
        private const int EntreOlhadas = 100, EsperaCarregar = 300, LimparDeNovo = 2000;
        /// <summary>Folga depois da duração da transição, e a duração de quem não conta a sua, como as vinhetas.</summary>
        private const int FolgaDaTransicao = 700, TransicaoSemDuracao = 3000;
        /// <summary>A prévia só muda um instante depois que a transição acaba.</summary>
        private const int PreviaDepois = 150;
        /// <summary>Uma foto menor do que isto, em bytes, é de uma cor só: a câmera não está mandando imagem.</summary>
        private const int LarguraDaFoto = 384, FotoVazia = 2000;

        private sealed class Endereco { public string Senha; public int Porta; }

        private sealed class Ordem
        {
            public Action<LinhaObs> Faz;
            /// <summary>Alguém espera a resposta desta ordem para mover a câmera.</summary>
            public bool Esconde;
        }

        private readonly Action<EstadoObs> _mudou;
        private readonly Action<RespostaObs> _escondeu;
        private readonly Action<string, byte[]> _fotografou;
        private readonly Action<bool> _abrir;
        private readonly Action<string> _registrar;
        private readonly int _entreTentativas;
        private readonly ConcurrentQueue<Ordem> _ordens = new ConcurrentQueue<Ordem>();
        private readonly AutoResetEvent _acorda = new AutoResetEvent(false);
        private readonly HashSet<string> _presas = new HashSet<string>();
        private readonly Stopwatch _parada = new Stopwatch(), _renovada = new Stopwatch();
        private readonly Thread _thread;
        private volatile Endereco _endereco;
        private volatile bool _fim, _trocando;
        private string _contado, _resumo;
        private EstadoObs _estado = new EstadoObs();
        /// <summary>A cena posta no ar para cobrir o giro, a que estava antes dela e a que deve estar no ar se ninguém mexeu no OBS.</summary>
        private volatile string _cobertura, _antes, _esperada;

        /// <param name="mudou">Chamado de outra thread, como os três seguintes.</param>
        /// <param name="escondeu">Toda ordem de esconder termina em Sim ou Não.</param>
        public ClienteObs(Action<EstadoObs> mudou, Action<RespostaObs> escondeu, Action<string, byte[]> fotografou, Action<string> registrar, Action<bool> abrir = null, int entreTentativas = 3000)
        {
            _abrir = abrir;
            _mudou = mudou;
            _escondeu = escondeu;
            _fotografou = fotografou;
            _registrar = registrar;
            _entreTentativas = entreTentativas;
            _thread = new Thread(Rodar) { IsBackground = true, Name = "OBS" };
            _thread.Start();
        }

        public void Abrir(bool pediram) => _abrir?.Invoke(pediram);
        public void Ligar(string senha, int porta) { _endereco = new Endereco { Senha = senha ?? "", Porta = porta }; _acorda.Set(); }
        public void Desligar() { _endereco = null; _acorda.Set(); }
        public void Esconder(Troca troca)
        {
            Mandar(l => Esconder(l, troca), esconde: true);
            if (_trocando) _escondeu(RespostaObs.Esperando); // a ordem só anda quando a transição de agora acabar
        }
        public void Revelar(string alvo) => Mandar(l => Revelar(l, alvo));
        public void Mostrar(string cena) => Mandar(l =>
        {
            if (!Existe(cena) || !Ir(l, cena, null)) return;
            _cobertura = _antes = null;
            _esperada = cena;
        });
        public void Fotografar(string fonte, string nome) => Mandar(l => Fotografar(l, fonte, nome));

        private void Mandar(Action<LinhaObs> faz, bool esconde = false)
        {
            _ordens.Enqueue(new Ordem { Faz = faz, Esconde = esconde });
            _acorda.Set();
        }

        public void Dispose()
        {
            if (_fim) return;
            _fim = true;
            _acorda.Set();
            _thread.Join(_cobertura == null ? 2000 : 5000); // com outra cena cobrindo a câmera, falta a transição de volta
        }

        private void Rodar()
        {
            Endereco anterior = null, desistiu = null;
            while (!_fim)
            {
                Endereco endereco = _endereco;
                if (endereco != anterior) { anterior = endereco; _contado = null; }
                if (endereco == null || endereco == desistiu)
                {
                    Recusar();
                    _acorda.WaitOne();
                    continue;
                }
                try { Conversar(endereco); }
                catch (Exception e) // seja o que for, vira "sem OBS": a câmera não pode parar por causa dele
                {
                    int codigo = (e as LinhaObs.Fechou)?.Codigo ?? 0;
                    if (codigo == SenhaErrada || codigo == Expulso) desistiu = endereco; // insistir não muda a resposta
                    Contar(new EstadoObs { Problema = codigo == SenhaErrada ? "senha" : "fechado" },
                        codigo == SenhaErrada ? "O OBS recusou a senha." : $"Sem conversa com o OBS na porta {endereco.Porta}: {e.Message}");
                }
                Recusar();
                if (!_fim && endereco == _endereco && endereco != desistiu) _acorda.WaitOne(_entreTentativas);
            }
        }

        private void Conversar(Endereco endereco)
        {
            using (LinhaObs linha = LinhaObs.Abrir(endereco.Porta, endereco.Senha))
            {
                _presas.Clear();
                while (!Listar(linha)) // o OBS aceita a ligação assim que abre, e só responde depois de carregar as cenas
                {
                    if (_fim || _endereco != endereco) return;
                    Recusar();
                    _acorda.WaitOne(EsperaCarregar);
                }
                Limpar(linha);
                if (_cobertura != null) Revelar(linha, null); // a ligação caiu com outra cena cobrindo a câmera
                Stopwatch ligadoHa = Stopwatch.StartNew();
                bool limpo = false, velha = false;
                while (!_fim && _endereco == endereco)
                {
                    while (_ordens.TryDequeue(out Ordem ordem)) ordem.Faz(linha);
                    if (_presas.Count > 0 && _renovada.ElapsedMilliseconds >= EntreRenovacoes) Renovar(linha);
                    velha |= linha.MudouALista();
                    if (velha) velha = !Listar(linha);
                    else if (linha.NoAr != null && linha.NoAr != _estado.NoAr) ContarLigado(_estado.Fontes, _estado.Cenas, linha.NoAr);
                    if (!limpo && _presas.Count == 0 && ligadoHa.ElapsedMilliseconds > LimparDeNovo)
                    {
                        limpo = true;
                        Limpar(linha); // um OBS que travou pode cumprir agora uma ordem da ligação anterior
                    }
                    _acorda.WaitOne(EntreOlhadas);
                }
                while (_ordens.TryDequeue(out Ordem ultima)) if (ultima.Esconde) _escondeu(RespostaObs.Nao); else ultima.Faz(linha);
                Revelar(linha, null);
                linha.Fechar();
            }
        }

        // ---------- esconder o giro ----------

        private void Esconder(LinhaObs linha, Troca troca)
        {
            var resposta = RespostaObs.Nao;
            Situacao antes = null;
            try
            {
                antes = Ver(linha);
                _esperada = antes.NoAr;
                if (Existe(troca.Alvo) && !MostraACamera(troca.Alvo, troca) && Ir(linha, troca.Alvo, antes))
                {
                    _cobertura = _antes = null; // a cena pedida já esconde
                    resposta = RespostaObs.Sim;
                }
                else if (!troca.Fontes.Any(f => EstaNoAr(linha, f))) resposta = RespostaObs.Sim;
                else if (Existe(troca.Cobertura) && !MostraACamera(troca.Cobertura, troca) && Ir(linha, troca.Cobertura, antes))
                {
                    _cobertura = troca.Cobertura;
                    _antes = antes.NoAr;
                    resposta = RespostaObs.Sim;
                }
                else if (Prender(linha, troca.Fontes)) resposta = RespostaObs.Sim;
            }
            finally { _escondeu(resposta); }
            ArrumarPrevia(linha, antes);
        }

        private void Revelar(LinhaObs linha, string alvo)
        {
            Tirar(linha);
            string vai = Existe(alvo) ? alvo : _cobertura != null ? _antes : null, esperada = _esperada;
            _cobertura = _antes = _esperada = null;
            if (vai == null) return;
            Situacao agora = Ver(linha);
            if (esperada != null && agora.NoAr != esperada) return; // trocaram a cena no OBS no meio do caminho: vale a escolha da pessoa
            Ir(linha, vai, null);
        }

        // ---------- cenas ----------

        private sealed class Situacao { public string NoAr, Previa; }

        private static Situacao Ver(LinhaObs linha)
        {
            Dictionary<string, object> r = linha.Pedir("GetSceneList", new { }, out _);
            return new Situacao { NoAr = Texto(r, "currentProgramSceneName"), Previa = Texto(r, "currentPreviewSceneName") };
        }

        /// <summary>
        /// No Modo estúdio, o OBS ignora uma troca pedida no meio de outra e ainda passa a achar que está na cena nova. Por isso cada uma
        /// espera a anterior acabar.
        /// </summary>
        /// <param name="antes">O que estava no ar e na prévia, quando quem pede arruma a prévia depois. Nulo: ela é arrumada aqui.</param>
        private bool Ir(LinhaObs linha, string cena, Situacao antes)
        {
            bool arruma = antes == null;
            if (linha.EmTransicao)
            {
                if (!arruma) _escondeu(RespostaObs.Esperando);
                Esperar(linha, linha.Fins, TransicaoSemDuracao + FolgaDaTransicao);
            }
            antes = antes ?? Ver(linha);
            if (Ver(linha).NoAr == cena) return true;
            int limite = Duracao(linha, cena) + FolgaDaTransicao, fins = linha.Fins;
            linha.Pedir("SetCurrentProgramScene", new { sceneName = cena }, out int codigo);
            if (codigo != Certo) { _registrar($"O OBS não foi para a cena {cena} (código {codigo})."); return false; }
            _esperada = cena;
            if (!arruma) _escondeu(RespostaObs.Esperando);
            Esperar(linha, fins, limite);
            if (arruma) { _esperada = null; ArrumarPrevia(linha, antes); }
            return true;
        }

        private void Esperar(LinhaObs linha, int fins, int limite)
        {
            _trocando = true;
            try { linha.EsperarFim(fins, limite); }
            finally { _trocando = false; }
        }

        private static int Duracao(LinhaObs linha, string cena)
        {
            int? propria = Numero(linha.Pedir("GetSceneSceneTransitionOverride", new { sceneName = cena }, out _), "transitionDuration");
            return propria ?? Numero(linha.Pedir("GetCurrentSceneTransition", new { }, out _), "transitionDuration") ?? TransicaoSemDuracao;
        }

        /// <summary>No Modo estúdio, cada transição joga para a prévia a cena que saiu do ar. Aqui ela volta para a que a pessoa tinha deixado.</summary>
        private static void ArrumarPrevia(LinhaObs linha, Situacao antes)
        {
            if (antes?.Previa == null) return;
            Situacao agora = Ver(linha);
            if (agora.NoAr == antes.NoAr) return;
            Thread.Sleep(PreviaDepois);
            agora = Ver(linha);
            if (agora.Previa != null && agora.Previa != antes.Previa) linha.Pedir("SetCurrentPreviewScene", new { sceneName = antes.Previa }, out _);
        }

        private bool Existe(string cena) => cena != null && _estado.Cenas.Any(c => c.Nome == cena);
        private bool MostraACamera(string cena, Troca troca) => _estado.Cenas.First(c => c.Nome == cena).Fontes.Intersect(troca.Fontes).Any();

        /// <summary>Na dúvida, está no ar.</summary>
        private static bool EstaNoAr(LinhaObs linha, string fonte) =>
            !(linha.Pedir("GetSourceActive", new { sourceName = fonte }, out _).TryGetValue("videoActive", out object ativa) && ativa is false);

        // ---------- imagem parada ----------

        private bool Prender(LinhaObs linha, string[] fontes)
        {
            bool alguma = false;
            foreach (string fonte in fontes)
            {
                int codigo = Por(linha, fonte);
                if (codigo == JaExiste) { Tirar(linha, fonte); codigo = Por(linha, fonte); }
                if (codigo != Certo) { _registrar($"O OBS não segurou a imagem de {fonte} (código {codigo})."); continue; }
                _presas.Add(fonte);
                alguma = true;
            }
            _parada.Restart();
            _renovada.Restart();
            return alguma;
        }

        private void Renovar(LinhaObs linha)
        {
            _renovada.Restart();
            foreach (string fonte in _presas)
                linha.Pedir("SetSourceFilterSettings", new { sourceName = fonte, filterName = Filtro, filterSettings = new { delay_ms = Atraso } }, out _);
        }

        private static int Por(LinhaObs linha, string fonte)
        {
            linha.Pedir("CreateSourceFilter", new { sourceName = fonte, filterName = Filtro, filterKind = TipoDoFiltro, filterSettings = new { delay_ms = Atraso } }, out int codigo);
            return codigo;
        }

        private static void Tirar(LinhaObs linha, string fonte) => linha.Pedir("RemoveSourceFilter", new { sourceName = fonte, filterName = Filtro }, out _);

        private void Tirar(LinhaObs linha)
        {
            if (_presas.Count == 0) return;
            foreach (string fonte in _presas) Tirar(linha, fonte);
            _presas.Clear();
            _registrar($"Imagem parada no OBS por {_parada.Elapsed.TotalSeconds:0.0} s.");
        }

        /// <summary>Tira o que sobrou de uma vez em que o programa ou a ligação caiu com a imagem parada.</summary>
        private void Limpar(LinhaObs linha) { foreach (FonteObs f in _estado.Fontes) Tirar(linha, f.Nome); }

        // ---------- foto ----------

        private void Fotografar(LinhaObs linha, string fonte, string nome)
        {
            string dados = Texto(linha.Pedir("GetSourceScreenshot",
                new { sourceName = fonte, imageFormat = "jpg", imageWidth = LarguraDaFoto, imageCompressionQuality = 80 }, out int codigo), "imageData");
            if (codigo != Certo || dados == null) return;
            byte[] foto = Convert.FromBase64String(dados.Substring(dados.IndexOf(',') + 1));
            if (foto.Length >= FotoVazia) _fotografou(nome, foto);
        }

        // ---------- o que existe no OBS ----------

        /// <returns>Falso se o OBS ainda está carregando: aí fica valendo o que já se sabia.</returns>
        private bool Listar(LinhaObs linha)
        {
            var fontes = new List<FonteObs>();
            Dictionary<string, object> entradas = linha.Pedir("GetInputList", new { }, out int pronto);
            if (pronto == Carregando) return false;
            foreach (Dictionary<string, object> entrada in Lista(entradas, "inputs"))
            {
                if (Texto(entrada, "unversionedInputKind") != TipoDaCamera) continue;
                string nome = Texto(entrada, "inputName");
                Dictionary<string, object> dados = linha.Pedir("GetInputSettings", new { inputName = nome }, out int codigo);
                if (codigo != Certo) continue;
                fontes.Add(new FonteObs { Nome = nome, Aparelho = Aparelho(Texto((Dictionary<string, object>)dados["inputSettings"], "video_device_id")) });
            }
            Dictionary<string, object> lista = linha.Pedir("GetSceneList", new { }, out _);
            var cenas = new List<CenaObs>();
            foreach (Dictionary<string, object> cena in Lista(lista, "scenes").OrderByDescending(c => Numero(c, "sceneIndex") ?? 0))
            {
                var dela = new HashSet<string>();
                Juntar(linha, Texto(cena, "sceneName"), false, new HashSet<string>(), dela);
                cenas.Add(new CenaObs { Nome = Texto(cena, "sceneName"), Fontes = dela.ToArray() });
            }
            linha.NoAr = Texto(lista, "currentProgramSceneName");
            ContarLigado(fontes.ToArray(), cenas.ToArray(), linha.NoAr);
            return true;
        }

        private static void Juntar(LinhaObs linha, string cena, bool grupo, HashSet<string> vistas, HashSet<string> fontes)
        {
            if (!vistas.Add(cena)) return;
            foreach (Dictionary<string, object> item in Lista(linha.Pedir(grupo ? "GetGroupSceneItemList" : "GetSceneItemList", new { sceneName = cena }, out _), "sceneItems"))
            {
                if (item.TryGetValue("sceneItemEnabled", out object visivel) && visivel is false) continue;
                string nome = Texto(item, "sourceName");
                fontes.Add(nome);
                bool eGrupo = item.TryGetValue("isGroup", out object g) && g is true;
                if (eGrupo || Texto(item, "sourceType") == "OBS_SOURCE_TYPE_SCENE") Juntar(linha, nome, eGrupo, vistas, fontes);
            }
        }

        private static IEnumerable<Dictionary<string, object>> Lista(Dictionary<string, object> dados, string nome) =>
            dados.TryGetValue(nome, out object v) && v is IEnumerable lista ? lista.Cast<Dictionary<string, object>>().ToList() : new List<Dictionary<string, object>>();

        private static string Texto(Dictionary<string, object> dados, string nome) => dados.TryGetValue(nome, out object v) ? v as string : null;
        private static int? Numero(Dictionary<string, object> dados, string nome) => dados.TryGetValue(nome, out object v) && v != null ? Convert.ToInt32(v) : (int?)null;

        /// <summary>O OBS guarda "nome:caminho", com os sinais # e : de dentro deles escritos como #22 e #3A.</summary>
        private static DispositivoVideo Aparelho(string texto)
        {
            string Decifrar(string t) => t.Replace("#3A", ":").Replace("#22", "#");
            string[] partes = (texto ?? "").Split(new[] { ':' }, 2);
            return new DispositivoVideo { Nome = Decifrar(partes[0]), Caminho = partes.Length > 1 ? Decifrar(partes[1]) : "" };
        }

        private void ContarLigado(FonteObs[] fontes, CenaObs[] cenas, string noAr) => Contar(new EstadoObs { Ligado = true, Fontes = fontes, Cenas = cenas, NoAr = noAr },
            "OBS ligado. Câmeras dele: " + (fontes.Length == 0 ? "nenhuma" : string.Join(", ", fontes.Select(f => $"{f.Nome} ({f.Aparelho.Nome}, {f.Aparelho.Chave})"))));

        /// <summary>Cada mudança conta uma vez, e não a cada tentativa.</summary>
        private void Contar(EstadoObs estado, string resumo)
        {
            _estado = estado;
            string tudo = resumo + "|" + estado.NoAr + "|" + string.Join("|", estado.Cenas.Select(c => c.Nome + ":" + string.Join(",", c.Fontes)));
            if (tudo == _contado) return;
            _contado = tudo;
            if (resumo != _resumo) _registrar(resumo);
            _resumo = resumo;
            _mudou(estado);
        }

        private void Recusar()
        {
            while (_ordens.TryDequeue(out Ordem ordem)) if (ordem.Esconde) _escondeu(RespostaObs.Nao);
        }
    }
}
