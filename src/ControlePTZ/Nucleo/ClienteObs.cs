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
    /// Segurar a imagem é pôr na câmera o "Atraso de vídeo (Async)", um filtro do próprio OBS: enquanto o atraso não se completa, ela fica
    /// no último quadro. Soltar é tirar o filtro, e ela volta ao vivo na hora. As cenas da equipe não mudam.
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
        private const int Certo = 100, JaExiste = 601, SenhaErrada = 4009, Expulso = 4011;
        private const int EntreOlhadas = 100, LimparDeNovo = 2000;

        private sealed class Alvo { public string Senha; public int Porta; }

        private readonly Action<EstadoObs> _mudou;
        private readonly Action<bool> _segurou;
        private readonly Action<string> _registrar;
        private readonly int _entreTentativas;
        /// <summary>As câmeras a segurar, ou nulo para soltar tudo.</summary>
        private readonly ConcurrentQueue<string[]> _ordens = new ConcurrentQueue<string[]>();
        private readonly AutoResetEvent _acorda = new AutoResetEvent(false);
        private readonly HashSet<string> _presas = new HashSet<string>();
        private readonly Stopwatch _parada = new Stopwatch(), _renovada = new Stopwatch();
        private readonly Thread _thread;
        private volatile Alvo _alvo;
        private volatile bool _fim;
        private string _contado;

        /// <param name="mudou">Chamado de outra thread, como os dois seguintes.</param>
        /// <param name="segurou">Toda ordem de segurar tem resposta: se a imagem parou ou não.</param>
        public ClienteObs(Action<EstadoObs> mudou, Action<bool> segurou, Action<string> registrar, int entreTentativas = 3000)
        {
            _mudou = mudou;
            _segurou = segurou;
            _registrar = registrar;
            _entreTentativas = entreTentativas;
            _thread = new Thread(Rodar) { IsBackground = true, Name = "OBS" };
            _thread.Start();
        }

        public void Ligar(string senha, int porta) { _alvo = new Alvo { Senha = senha ?? "", Porta = porta }; _acorda.Set(); }
        public void Desligar() { _alvo = null; _acorda.Set(); }
        public void Segurar(string[] fontes) { _ordens.Enqueue(fontes); _acorda.Set(); }
        public void Soltar() { _ordens.Enqueue(null); _acorda.Set(); }

        public void Dispose()
        {
            if (_fim) return;
            _fim = true;
            _acorda.Set();
            _thread.Join(2000);
        }

        private void Rodar()
        {
            Alvo anterior = null, desistiu = null;
            while (!_fim)
            {
                Alvo alvo = _alvo;
                if (alvo != anterior) { anterior = alvo; _contado = null; }
                if (alvo == null || alvo == desistiu)
                {
                    Recusar();
                    _acorda.WaitOne();
                    continue;
                }
                try { Conversar(alvo); }
                catch (Exception e) // seja o que for, vira "sem OBS": a câmera não pode parar por causa dele
                {
                    int codigo = (e as LinhaObs.Fechou)?.Codigo ?? 0;
                    if (codigo == SenhaErrada || codigo == Expulso) desistiu = alvo; // insistir não muda a resposta
                    Contar(new EstadoObs { Problema = codigo == SenhaErrada ? "senha" : "fechado" },
                        codigo == SenhaErrada ? "O OBS recusou a senha." : $"Sem conversa com o OBS na porta {alvo.Porta}: {e.Message}");
                }
                Recusar();
                if (!_fim && alvo == _alvo && alvo != desistiu) _acorda.WaitOne(_entreTentativas);
            }
        }

        private void Conversar(Alvo alvo)
        {
            using (LinhaObs linha = LinhaObs.Abrir(alvo.Porta, alvo.Senha))
            {
                _presas.Clear();
                FonteObs[] fontes = Listar(linha);
                Limpar(linha, fontes);
                ContarLigado(fontes);
                Stopwatch ligadoHa = Stopwatch.StartNew();
                bool limpo = false;
                while (!_fim && _alvo == alvo)
                {
                    while (_ordens.TryDequeue(out string[] ordem))
                        if (ordem == null) Tirar(linha); else Prender(linha, ordem);
                    if (_presas.Count > 0 && _renovada.ElapsedMilliseconds >= EntreRenovacoes) Renovar(linha);
                    if (linha.AsEntradasMudaram()) ContarLigado(fontes = Listar(linha));
                    if (!limpo && _presas.Count == 0 && ligadoHa.ElapsedMilliseconds > LimparDeNovo)
                    {
                        limpo = true;
                        Limpar(linha, fontes); // um OBS que travou pode cumprir agora uma ordem da ligação anterior
                    }
                    _acorda.WaitOne(EntreOlhadas);
                }
                Tirar(linha);
                linha.Fechar();
            }
        }

        private void Prender(LinhaObs linha, string[] fontes)
        {
            bool alguma = false;
            try
            {
                foreach (string fonte in fontes)
                {
                    int codigo = Por(linha, fonte);
                    if (codigo == JaExiste) { Tirar(linha, fonte); codigo = Por(linha, fonte); }
                    if (codigo != Certo) { _registrar($"O OBS não segurou a imagem de {fonte} (código {codigo})."); continue; }
                    _presas.Add(fonte);
                    alguma = true;
                }
            }
            finally { _segurou(alguma); }
            _parada.Restart();
            _renovada.Restart();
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
        private static void Limpar(LinhaObs linha, FonteObs[] fontes) { foreach (FonteObs f in fontes) Tirar(linha, f.Nome); }

        private static FonteObs[] Listar(LinhaObs linha)
        {
            var lista = new List<FonteObs>();
            foreach (Dictionary<string, object> entrada in ((IEnumerable)linha.Pedir("GetInputList", new { }, out _)["inputs"]).Cast<Dictionary<string, object>>())
            {
                if ((string)entrada["unversionedInputKind"] != TipoDaCamera) continue;
                string nome = (string)entrada["inputName"];
                Dictionary<string, object> dados = linha.Pedir("GetInputSettings", new { inputName = nome }, out int codigo);
                if (codigo != Certo) continue;
                ((Dictionary<string, object>)dados["inputSettings"]).TryGetValue("video_device_id", out object aparelho);
                lista.Add(new FonteObs { Nome = nome, Aparelho = Aparelho(aparelho as string) });
            }
            return lista.ToArray();
        }

        /// <summary>O OBS guarda "nome:caminho", com os sinais # e : de dentro deles escritos como #22 e #3A.</summary>
        private static DispositivoVideo Aparelho(string texto)
        {
            string Decifrar(string t) => t.Replace("#3A", ":").Replace("#22", "#");
            string[] partes = (texto ?? "").Split(new[] { ':' }, 2);
            return new DispositivoVideo { Nome = Decifrar(partes[0]), Caminho = partes.Length > 1 ? Decifrar(partes[1]) : "" };
        }

        private void ContarLigado(FonteObs[] fontes) => Contar(new EstadoObs { Ligado = true, Fontes = fontes },
            "OBS ligado. Câmeras dele: " + (fontes.Length == 0 ? "nenhuma" : string.Join(", ", fontes.Select(f => $"{f.Nome} ({f.Aparelho.Nome}, {f.Aparelho.Chave})"))));

        /// <summary>Cada mudança conta uma vez, e não a cada tentativa.</summary>
        private void Contar(EstadoObs estado, string resumo)
        {
            if (resumo == _contado) return;
            _contado = resumo;
            _registrar(resumo);
            _mudou(estado);
        }

        private void Recusar()
        {
            while (_ordens.TryDequeue(out string[] ordem)) if (ordem != null) _segurou(false);
        }
    }
}
