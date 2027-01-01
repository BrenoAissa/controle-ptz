using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ControlePTZ.Nucleo
{
    /// <summary>
    /// Uma ligação com o servidor WebSocket do OBS, no protocolo 5 em JSON (docs/generated/protocol.md de obsproject/obs-websocket).
    /// Faz um pedido por vez, sempre na mesma thread.
    /// </summary>
    internal sealed class LinhaObs : IDisposable
    {
        private const int Saudacao = 0, Identificar = 1, Identificado = 2, Aviso = 5, Pedido = 6, Resposta = 7;
        /// <summary>Entradas e coleção de cenas. No meio da troca de coleção o OBS não conta o que mudou nas entradas, só o fim dela.</summary>
        private const int Avisos = 1 << 3 | 1 << 1;
        /// <summary>Ninguém espera pela resposta: a folga é para um computador ocupado com a transmissão não derrubar a ligação à toa.</summary>
        private const int EsperaResposta = 5000;
        private const int EsperaLigar = 3000, EsperaFechar = 300;
        private static readonly string[] MudamALista = { "InputCreated", "InputRemoved", "InputNameChanged", "InputSettingsChanged", "CurrentSceneCollectionChanged" };

        public sealed class Fechou : Exception
        {
            public int Codigo { get; }
            public Fechou(int codigo) : base($"o OBS fechou a ligação (código {codigo})") => Codigo = codigo;
        }

        private readonly ClientWebSocket _tomada = new ClientWebSocket();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
        private Task<Dictionary<string, object>> _lendo;
        private int _numero;
        private bool _mudaram;

        private LinhaObs() { }

        public static LinhaObs Abrir(int porta, string senha)
        {
            var linha = new LinhaObs();
            try { linha.Entrar(porta, senha); return linha; }
            catch { linha.Dispose(); throw; }
        }

        private void Entrar(int porta, string senha)
        {
            _tomada.Options.AddSubProtocol("obswebsocket.json");
            _tomada.Options.Proxy = null; // é neste computador: o proxy da rede não entra na conversa
            Esperar(_tomada.ConnectAsync(new Uri("ws://127.0.0.1:" + porta), CancellationToken.None), EsperaLigar, "ao abrir a ligação");
            _lendo = Ler();
            Dictionary<string, object> saudacao = Receber(Saudacao, EsperaLigar, "na saudação");
            var eu = new Dictionary<string, object> { ["rpcVersion"] = 1, ["eventSubscriptions"] = Avisos };
            if (saudacao.TryGetValue("authentication", out object a) && a is Dictionary<string, object> desafio)
                eu["authentication"] = Hash(Hash(senha + desafio["salt"]) + desafio["challenge"]);
            Mandar(Identificar, eu);
            Receber(Identificado, EsperaLigar, "ao conferir a senha");
        }

        /// <returns>Os dados da resposta, vazios se ela não trouxe nenhum.</returns>
        public Dictionary<string, object> Pedir(string tipo, object dados, out int codigo)
        {
            string numero = (++_numero).ToString();
            Mandar(Pedido, new { requestType = tipo, requestId = numero, requestData = dados });
            Dictionary<string, object> resposta;
            do resposta = Receber(Resposta, EsperaResposta, "em " + tipo); while ((string)resposta["requestId"] != numero);
            codigo = Convert.ToInt32(((Dictionary<string, object>)resposta["requestStatus"])["code"]);
            return resposta.TryGetValue("responseData", out object d) && d is Dictionary<string, object> r ? r : new Dictionary<string, object>();
        }

        /// <summary>Lê o que o OBS mandou por conta própria. Se ele fechou, é aqui que se descobre.</summary>
        public bool AsEntradasMudaram()
        {
            while (_lendo.IsCompleted) Anotar(Proxima(0, "em um aviso"));
            bool mudaram = _mudaram;
            _mudaram = false;
            return mudaram;
        }

        public void Fechar()
        {
            try
            {
                Esperar(_tomada.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None), EsperaFechar, "ao fechar");
                Esperar(_lendo, EsperaFechar, "ao fechar");
            }
            catch (Exception e) when (e is WebSocketException || e is Fechou || e is TimeoutException || e is InvalidOperationException || e is IOException) { }
        }

        public void Dispose()
        {
            _tomada.Abort();
            _tomada.Dispose();
        }

        private Dictionary<string, object> Receber(int tipo, int limite, string etapa)
        {
            for (;;)
            {
                Dictionary<string, object> m = Proxima(limite, etapa);
                if (Convert.ToInt32(m["op"]) == tipo) return (Dictionary<string, object>)m["d"];
                Anotar(m);
            }
        }

        private void Anotar(Dictionary<string, object> m)
        {
            if (Convert.ToInt32(m["op"]) == Aviso && MudamALista.Contains(((Dictionary<string, object>)m["d"])["eventType"] as string)) _mudaram = true;
        }

        private Dictionary<string, object> Proxima(int limite, string etapa)
        {
            Esperar(_lendo, limite, etapa);
            Dictionary<string, object> m = _lendo.Result;
            _lendo = Ler();
            return m;
        }

        private async Task<Dictionary<string, object>> Ler()
        {
            var parte = new ArraySegment<byte>(new byte[16384]);
            using (var tudo = new MemoryStream())
                for (;;)
                {
                    WebSocketReceiveResult r = await _tomada.ReceiveAsync(parte, CancellationToken.None).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) throw new Fechou((int)(_tomada.CloseStatus ?? 0));
                    tudo.Write(parte.Array, 0, r.Count);
                    if (r.EndOfMessage) return _json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(tudo.GetBuffer(), 0, (int)tudo.Length));
                }
        }

        private void Mandar(int tipo, object dados)
        {
            byte[] texto = Encoding.UTF8.GetBytes(_json.Serialize(new { op = tipo, d = dados }));
            Esperar(_tomada.SendAsync(new ArraySegment<byte>(texto), WebSocketMessageType.Text, true, CancellationToken.None), EsperaResposta, "ao receber o pedido");
        }

        private static void Esperar(Task tarefa, int limite, string etapa)
        {
            if (Task.WaitAny(new[] { tarefa }, limite) < 0) throw new TimeoutException("o OBS demorou demais " + etapa);
            tarefa.GetAwaiter().GetResult();
        }

        private static string Hash(string texto)
        {
            using (SHA256 sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(texto)));
        }
    }
}
