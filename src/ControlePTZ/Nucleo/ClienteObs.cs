using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ControlePTZ.Motor.Usb;

namespace ControlePTZ.Nucleo
{
    /// <summary>
    /// Fala com o OBS deste computador pelo servidor WebSocket que já vem nele. Só lê: quais câmeras existem lá e a imagem de uma delas.
    /// </summary>
    public sealed class ClienteObs : IObs, IDisposable
    {
        private const string TipoDaCamera = "dshow_input";
        /// <summary>Uma foto menor do que isto, em bytes, é de uma cor só: a câmera não está mandando imagem.</summary>
        private const int LarguraDaFoto = 384, FotoVazia = 2000;
        private const int Certo = 100, SenhaErrada = 4009, Expulso = 4011;
        private const int EntreOlhadas = 100;

        private sealed class Alvo { public string Senha; public int Porta; }

        private readonly Action<EstadoObs> _mudou;
        private readonly Action<string, byte[]> _fotografou;
        private readonly Action<string> _registrar;
        private readonly int _entreTentativas;
        /// <summary>De qual câmera tirar a foto e o nome que volta com ela.</summary>
        private readonly ConcurrentQueue<KeyValuePair<string, string>> _pedidas = new ConcurrentQueue<KeyValuePair<string, string>>();
        private readonly AutoResetEvent _acorda = new AutoResetEvent(false);
        private readonly Thread _thread;
        private volatile Alvo _alvo;
        private volatile bool _fim;
        private string _contado;

        /// <param name="mudou">Chamado de outra thread, como os dois seguintes.</param>
        public ClienteObs(Action<EstadoObs> mudou, Action<string, byte[]> fotografou, Action<string> registrar, int entreTentativas = 3000)
        {
            _mudou = mudou;
            _fotografou = fotografou;
            _registrar = registrar;
            _entreTentativas = entreTentativas;
            _thread = new Thread(Rodar) { IsBackground = true, Name = "OBS" };
            _thread.Start();
        }

        public void Ligar(string senha, int porta) { _alvo = new Alvo { Senha = senha ?? "", Porta = porta }; _acorda.Set(); }
        public void Desligar() { _alvo = null; _acorda.Set(); }
        public void Fotografar(string fonte, string nome) { _pedidas.Enqueue(new KeyValuePair<string, string>(fonte, nome)); _acorda.Set(); }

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
                while (_pedidas.TryDequeue(out _)) { } // foto pedida sem ligação não sai mais tarde: a câmera já pode estar em outro lugar
                Alvo alvo = _alvo;
                if (alvo != anterior) { anterior = alvo; _contado = null; }
                if (alvo == null || alvo == desistiu)
                {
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
                if (!_fim && alvo == _alvo && alvo != desistiu) _acorda.WaitOne(_entreTentativas);
            }
        }

        private void Conversar(Alvo alvo)
        {
            using (LinhaObs linha = LinhaObs.Abrir(alvo.Porta, alvo.Senha))
            {
                ContarLigado(Listar(linha));
                while (!_fim && _alvo == alvo)
                {
                    while (_pedidas.TryDequeue(out KeyValuePair<string, string> pedida)) Fotografar(linha, pedida.Key, pedida.Value);
                    if (linha.AsEntradasMudaram()) ContarLigado(Listar(linha));
                    _acorda.WaitOne(EntreOlhadas);
                }
                linha.Fechar();
            }
        }

        private void Fotografar(LinhaObs linha, string fonte, string nome)
        {
            Dictionary<string, object> resposta = linha.Pedir("GetSourceScreenshot",
                new { sourceName = fonte, imageFormat = "jpg", imageWidth = LarguraDaFoto, imageCompressionQuality = 80 }, out int codigo);
            if (codigo != Certo) { _registrar($"O OBS não deu a imagem de {fonte} (código {codigo})."); return; }
            string dados = (string)resposta["imageData"]; // vem como "data:image/jpg;base64,…"
            byte[] foto = Convert.FromBase64String(dados.Substring(dados.IndexOf(',') + 1));
            if (foto.Length >= FotoVazia) _fotografou(nome, foto);
            else _registrar($"A imagem de {fonte} no OBS está vazia.");
        }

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
    }
}
