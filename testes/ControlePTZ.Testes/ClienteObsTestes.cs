using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>
    /// Imita o servidor WebSocket que vem no OBS, pelo protocolo 5 publicado em obsproject/obs-websocket:
    /// saudação com desafio, senha, lista de entradas, filtros e os códigos de erro.
    /// </summary>
    internal sealed partial class ServidorObs : IDisposable
    {
        private const string Sal = "c2FsIGRlIHRlc3Rl", Desafio = "ZGVzYWZpbyBkZSB0ZXN0ZQ==";
        private readonly TcpListener _escuta;
        private readonly List<TcpClient> _clientes = new List<TcpClient>();
        private readonly object _tranca = new object();

        public string Senha;
        /// <summary>Aceita a ligação e não diz mais nada, como um OBS travado.</summary>
        public volatile bool Mudo;
        /// <summary>Abrindo ou trocando a coleção de cenas: o OBS aceita a ligação, e responde a cada pedido que ainda não está pronto.</summary>
        public volatile bool Carregando;
        /// <summary>Quantos pedidos ainda vão ouvir que ele não está pronto. Serve para o OBS que fica pronto no meio de uma lista.</summary>
        public int Recusas;
        public int Ligacoes;
        public readonly ConcurrentDictionary<string, string> Entradas = new ConcurrentDictionary<string, string>();
        /// <summary>Entrada → filtros dela, com o tipo e o atraso.</summary>
        public readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> Filtros = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
        public readonly ConcurrentQueue<string> Pedidos = new ConcurrentQueue<string>();
        private readonly ConcurrentDictionary<string, long> _renovado = new ConcurrentDictionary<string, long>();
        private readonly Stopwatch _relogio = Stopwatch.StartNew();
        /// <summary>O maior tempo que o filtro ficou guardando quadros sem jogar fora.</summary>
        public long MaiorAcumulo;

        /// <summary>
        /// Como no async-delay-filter.c do OBS: posto o filtro, a imagem para; completado o atraso sem novidade, ela volta a andar atrasada.
        /// Cada ajuste recomeça a conta e joga fora os quadros guardados.
        /// </summary>
        public bool Congelada(string entrada) => !Filtros[entrada].IsEmpty && _relogio.ElapsedMilliseconds - _renovado[entrada] < 2500;

        private void Recomecar(string entrada)
        {
            long agora = _relogio.ElapsedMilliseconds;
            if (_renovado.TryGetValue(entrada, out long antes) && !Filtros[entrada].IsEmpty) MaiorAcumulo = Math.Max(MaiorAcumulo, agora - antes);
            _renovado[entrada] = agora;
        }

        private static int _ultimaPorta = 21000 + Process.GetCurrentProcess().Id % 9000;
        private volatile bool _fechado;

        public int Porta { get; }

        /// <summary>Os testes do motor abrem outro processo, que herdaria a porta e a deixaria presa enquanto vivesse.</summary>
        private static void NaoHerdar(Socket s) => SetHandleInformation(s.Handle, 1, 0);
        [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle, int mascara, int valor);

        /// <summary>
        /// Uma porta só deste teste, fora da faixa que o Windows distribui sozinho (49152 em diante). Dentro dela, quem insiste em ligar
        /// em uma porta fechada pode acabar ligado nele mesmo ou no servidor de outro teste.
        /// </summary>
        /// <remarks>Para quem vai abrir o servidor só mais tarde. O próprio servidor escolhe a dele ao abrir.</remarks>
        public static int PortaLivre()
        {
            for (;;)
            {
                int porta = Interlocked.Increment(ref _ultimaPorta);
                var prova = new TcpListener(IPAddress.Loopback, porta);
                try { prova.Start(); return porta; }
                catch (SocketException) { }
                finally { prova.Stop(); }
            }
        }

        public ServidorObs(string senha = null, int? porta = null)
        {
            Senha = senha;
            Entrada("Câmera PTZ", @"UVC Camera:\\?\usb#22vid_1111&pid_2222&mi_00#227&1a2b3c&0&0000#22{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global");
            // Abrir já é a prova. Sondar a porta e fechar antes deixaria o Windows soltando ela bem na hora de usar.
            for (Stopwatch t = Stopwatch.StartNew(); ;)
            {
                Porta = porta ?? Interlocked.Increment(ref _ultimaPorta);
                _escuta = new TcpListener(IPAddress.Loopback, Porta);
                NaoHerdar(_escuta.Server);
                try { _escuta.Start(); break; }
                catch (SocketException) when (t.ElapsedMilliseconds < 3000) { Thread.Sleep(20); }
            }
            new Thread(Aceitar) { IsBackground = true }.Start();
        }

        public void Entrada(string nome, string aparelho) { Entradas[nome] = aparelho; Filtros.TryAdd(nome, new ConcurrentDictionary<string, string>()); }

        public void Derrubar() { lock (_tranca) { foreach (TcpClient c in _clientes) c.Close(); _clientes.Clear(); } }
        public void Dispose() { _fechado = true; _escuta.Stop(); Derrubar(); }

        private void Aceitar()
        {
            while (!_fechado)
                try
                {
                    TcpClient c = _escuta.AcceptTcpClient();
                    lock (_tranca) _clientes.Add(c);
                    Interlocked.Increment(ref Ligacoes);
                    new Thread(() => { try { Atender(c.GetStream()); } catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException) { } finally { c.Close(); } }) { IsBackground = true }.Start();
                }
                catch (Exception e) when (e is SocketException || e is InvalidOperationException) { } // alguém desistiu antes de ser atendido
        }

        private void Atender(NetworkStream rede)
        {
            string cabecalho = "";
            while (!cabecalho.EndsWith("\r\n\r\n")) { int b = rede.ReadByte(); if (b < 0) return; cabecalho += (char)b; }
            string chave = Regex.Match(cabecalho, @"Sec-WebSocket-Key: (\S+)", RegexOptions.IgnoreCase).Groups[1].Value;
            string aceite = Convert.ToBase64String(SHA1.Create().ComputeHash(Encoding.ASCII.GetBytes(chave + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            string resposta = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + aceite + "\r\n"
                + (cabecalho.Contains("obswebsocket.json") ? "Sec-WebSocket-Protocol: obswebsocket.json\r\n" : "") + "\r\n";
            rede.Write(Encoding.ASCII.GetBytes(resposta), 0, resposta.Length);
            if (Mudo) { Thread.Sleep(Timeout.Infinite); return; }

            string desafio = Senha == null ? "" : $",\"authentication\":{{\"challenge\":\"{Desafio}\",\"salt\":\"{Sal}\"}}";
            Mandar(rede, "{\"op\":0,\"d\":{\"obsStudioVersion\":\"33.1.0\",\"obsWebSocketVersion\":\"5.7.3\",\"rpcVersion\":1" + desafio + "}}");
            Dictionary<string, object> identificacao = Ler(rede);
            if (identificacao == null) return;
            var dados = (Dictionary<string, object>)identificacao["d"];
            if (Senha != null && !(dados.TryGetValue("authentication", out object prova) && (string)prova == Hash(Hash(Senha + Sal) + Desafio)))
            {
                byte[] motivo = Encoding.UTF8.GetBytes("Authentication failed.");
                Quadro(rede, 8, new byte[] { 4009 >> 8, 4009 & 255 }.Concat(motivo).ToArray());
                Thread.Sleep(200);
                return;
            }
            Assert.Equal(1, identificacao["op"]);
            Mandar(rede, "{\"op\":2,\"d\":{\"negotiatedRpcVersion\":1}}");
            lock (_tranca) _prontos.Add(new KeyValuePair<NetworkStream, int>(rede, (int)dados["eventSubscriptions"]));
            for (Dictionary<string, object> m; (m = Ler(rede)) != null;)
            {
                while (Mudo) Thread.Sleep(20);
                var d = (Dictionary<string, object>)m["d"];
                var pedido = d.TryGetValue("requestData", out object r) ? r as Dictionary<string, object> : null;
                string tipo = (string)d["requestType"];
                Pedidos.Enqueue(tipo);
                int codigo = 207;
                string extra = Carregando || Interlocked.Decrement(ref Recusas) >= 0 ? "" : Responder(tipo, pedido ?? new Dictionary<string, object>(), out codigo);
                Mandar(rede, $"{{\"op\":7,\"d\":{{\"requestType\":\"{tipo}\",\"requestId\":\"{d["requestId"]}\",\"requestStatus\":{{\"result\":{(codigo == 100 ? "true" : "false")},\"code\":{codigo}}}{extra}}}}}");
            }
        }

        /// <summary>Quem está ligado e as categorias de aviso que assinou.</summary>
        private readonly List<KeyValuePair<NetworkStream, int>> _prontos = new List<KeyValuePair<NetworkStream, int>>();

        private static int Categoria(string evento) => evento.StartsWith("CurrentSceneCollection") ? 1 << 1 : evento.StartsWith("SceneTransition") ? 1 << 4
            : evento.StartsWith("SceneItem") ? 1 << 7 : evento.StartsWith("Input") ? 1 << 3 : 1 << 2;

        /// <summary>O OBS conta alguma coisa por conta própria, a quem assinou a categoria dela.</summary>
        public void Avisar(string evento, object dados = null)
        {
            string extra = new JavaScriptSerializer().Serialize(dados ?? new { });
            lock (_tranca) foreach (NetworkStream rede in _prontos.Where(p => (p.Value & Categoria(evento)) != 0).Select(p => p.Key)) try { Mandar(rede, $"{{\"op\":5,\"d\":{{\"eventType\":\"{evento}\",\"eventIntent\":8,\"eventData\":{extra}}}}}"); } catch (Exception e) when (e is IOException || e is ObjectDisposedException) { }
        }

        private string Responder(string tipo, Dictionary<string, object> p, out int codigo)
        {
            var js = new JavaScriptSerializer();
            string De(string nome) => p.TryGetValue(nome, out object v) ? (string)v : null;
            codigo = 100;
            switch (tipo)
            {
                case "GetInputList":
                    return ",\"responseData\":{\"inputs\":" + js.Serialize(Entradas.Keys.OrderBy(k => k).Select(k => new { inputName = k, inputKind = "dshow_input", unversionedInputKind = "dshow_input", inputUuid = k })) + "}";
                case "GetInputSettings":
                    if (!Entradas.TryGetValue(De("inputName"), out string aparelho)) { codigo = 600; return ""; }
                    return ",\"responseData\":{\"inputKind\":\"dshow_input\",\"inputSettings\":" + (aparelho == null ? "{}" : js.Serialize(new { video_device_id = aparelho })) + "}";
                case "CreateSourceFilter":
                    if (!Filtros.TryGetValue(De("sourceName"), out var filtros)) { codigo = 600; return ""; }
                    string ajustes = js.Serialize(p["filterSettings"]);
                    if (filtros.ContainsKey(De("filterName"))) { codigo = 601; return ""; }
                    _renovado[De("sourceName")] = _relogio.ElapsedMilliseconds;
                    filtros[De("filterName")] = De("filterKind") + ajustes;
                    return "";
                case "SetSourceFilterSettings":
                    if (!Filtros.TryGetValue(De("sourceName"), out var dela) || !dela.ContainsKey(De("filterName"))) { codigo = 600; return ""; }
                    Recomecar(De("sourceName"));
                    return "";
                case "RemoveSourceFilter":
                    if (!Filtros.TryGetValue(De("sourceName"), out var deles) || !deles.TryRemove(De("filterName"), out _)) codigo = 600;
                    return "";
                default: return ResponderCenas(tipo, De, out codigo);
            }
        }

        private static string Hash(string texto) => Convert.ToBase64String(SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(texto)));

        private static void Mandar(NetworkStream rede, string texto) => Quadro(rede, 1, Encoding.UTF8.GetBytes(texto));

        private static void Quadro(NetworkStream rede, int tipo, byte[] dados)
        {
            var tudo = new List<byte> { (byte)(0x80 | tipo) };
            if (dados.Length < 126) tudo.Add((byte)dados.Length);
            else { tudo.Add(126); tudo.Add((byte)(dados.Length >> 8)); tudo.Add((byte)dados.Length); }
            tudo.AddRange(dados);
            lock (rede) rede.Write(tudo.ToArray(), 0, tudo.Count);
        }

        private static byte[] Exato(NetworkStream rede, int quantos)
        {
            var dados = new byte[quantos];
            for (int lidos = 0; lidos < quantos;) { int n = rede.Read(dados, lidos, quantos - lidos); if (n <= 0) throw new IOException("fechou"); lidos += n; }
            return dados;
        }

        private static Dictionary<string, object> Ler(NetworkStream rede)
        {
            for (;;)
            {
                byte[] inicio = Exato(rede, 2);
                int tipo = inicio[0] & 15, tamanho = inicio[1] & 127;
                Assert.True((inicio[1] & 128) != 0, "o cliente tem de mascarar");
                if (tamanho == 126) { byte[] t = Exato(rede, 2); tamanho = t[0] << 8 | t[1]; }
                byte[] mascara = Exato(rede, 4), dados = Exato(rede, tamanho);
                for (int i = 0; i < tamanho; i++) dados[i] ^= mascara[i % 4];
                if (tipo == 8) { Quadro(rede, 8, dados.Take(2).ToArray()); return null; }
                if (tipo == 1) return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(dados));
            }
        }
    }

    /// <summary>Aqui o tempo e a rede são de verdade.</summary>
    public abstract class ComObsDeVerdade : IDisposable
    {
        private protected readonly ConcurrentQueue<EstadoObs> _estados = new ConcurrentQueue<EstadoObs>();
        private protected readonly ConcurrentQueue<RespostaObs> _respostas = new ConcurrentQueue<RespostaObs>();
        private protected readonly ConcurrentQueue<KeyValuePair<string, string>> _fotos = new ConcurrentQueue<KeyValuePair<string, string>>();
        private protected readonly ConcurrentQueue<string> _registro = new ConcurrentQueue<string>();
        private protected ServidorObs _obs;
        private protected ClienteObs _cliente;

        private protected ClienteObs Ligar(string senha = "", string doObs = null, Action<ServidorObs> muda = null)
        {
            _obs = new ServidorObs(doObs);
            muda?.Invoke(_obs);
            _cliente = Novo();
            _cliente.Ligar(senha, _obs.Porta);
            return _cliente;
        }

        private protected ClienteObs Novo() => new ClienteObs(_estados.Enqueue, _respostas.Enqueue,
            (nome, foto) => _fotos.Enqueue(new KeyValuePair<string, string>(nome, Encoding.UTF8.GetString(foto))), _registro.Enqueue, entreTentativas: 200);

        private protected void Segurar(string camera = "Câmera PTZ") => _cliente.Esconder(new Troca { Fontes = new[] { camera } });

        public void Dispose() { _cliente?.Dispose(); _obs?.Dispose(); }

        private protected void Espera(Func<bool> pronto, string oQue, int limite = 5000)
        {
            for (Stopwatch t = Stopwatch.StartNew(); !pronto(); Thread.Sleep(5))
                if (t.ElapsedMilliseconds > limite) throw new TimeoutException($"Não aconteceu: {oQue}. Registro: {string.Join(" | ", _registro)}. Pedidos: {string.Join(", ", _obs.Pedidos)}");
        }

        private protected EstadoObs Agora => _estados.LastOrDefault();
        private protected void EsperaLigar() => Espera(() => Agora?.Ligado == true, "ligar");
        private protected ConcurrentDictionary<string, string> Filtros(string entrada = "Câmera PTZ") => _obs.Filtros[entrada];
    }

    public sealed class ClienteObsTestes : ComObsDeVerdade
    {
        [Fact]
        public void Liga_sem_senha_e_conta_quais_cameras_existem_no_obs()
        {
            Ligar();
            _obs.Entrada("Celular", null); // entrada que ainda não escolheu aparelho
            EsperaLigar();
            Espera(() => Agora.Fontes.Length > 0, "listar");
            FonteObs camera = Agora.Fontes.Single(f => f.Nome == "Câmera PTZ");
            Assert.Equal("UVC Camera", camera.Aparelho.Nome);
            Assert.Equal("usb-1111-2222", camera.Aparelho.Chave);
            Assert.Equal(@"\\?\usb#vid_1111&pid_2222&mi_00#7&1a2b3c&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global", camera.Aparelho.Caminho);
        }

        [Fact]
        public void Liga_com_a_senha_do_obs()
        {
            Ligar("senha çom acento", "senha çom acento");
            EsperaLigar();
            Assert.Null(Agora.Problema);
            Assert.DoesNotContain(_registro, r => r.Contains("senha çom"));
        }

        [Fact]
        public void Senha_errada_avisa_e_nao_fica_insistindo()
        {
            Ligar("errada", "certa");
            Espera(() => Agora?.Problema == "senha", "recusar");
            Assert.False(Agora.Ligado);
            Thread.Sleep(900);
            Assert.Equal(1, _obs.Ligacoes);
            _cliente.Ligar("certa", _obs.Porta);
            EsperaLigar();
        }

        [Fact]
        public void Segurar_poe_o_filtro_de_atraso_na_camera_e_soltar_tira()
        {
            Ligar();
            EsperaLigar();
            Segurar();
            Espera(() => !_respostas.IsEmpty, "segurar");
            Assert.Equal(RespostaObs.Sim, _respostas.Single());
            Assert.Equal("async_delay_filter{\"delay_ms\":2500}", Filtros().Single().Value);
            Assert.Contains("Controle PTZ", Filtros().Single().Key); // quem olhar os filtros no OBS entende de quem é

            _cliente.Revelar(null);
            Espera(() => Filtros().IsEmpty, "soltar");
        }

        [Fact]
        public void Segura_e_solta_rapido()
        {
            Ligar();
            EsperaLigar();
            var tempos = new List<long>();
            for (int i = 1; i <= 20; i++)
            {
                Stopwatch t = Stopwatch.StartNew();
                Segurar();
                Espera(() => _respostas.Count == i, "segurar");
                tempos.Add(t.ElapsedMilliseconds);
                _cliente.Revelar(null);
                Espera(() => Filtros().IsEmpty, "soltar");
            }
            Assert.InRange(tempos.OrderBy(t => t).ElementAt(10), 0, 60);
        }

        [Fact]
        public void Camera_que_sumiu_do_obs_nao_segura()
        {
            Ligar();
            EsperaLigar();
            Segurar("Não existe");
            Espera(() => !_respostas.IsEmpty, "responder");
            Assert.Equal(RespostaObs.Nao, _respostas.Single());
        }

        [Fact]
        public void Filtro_esquecido_de_outra_vez_sai_ao_ligar()
        {
            Ligar();
            EsperaLigar();
            Segurar();
            Espera(() => Filtros().Count == 1, "segurar");
            _obs.Derrubar(); // a ligação caiu com a imagem parada
            Espera(() => _obs.Ligacoes >= 2 && Filtros().IsEmpty, "voltar ao vivo");
        }

        [Fact]
        public void Fechar_o_programa_com_a_imagem_parada_devolve_a_live()
        {
            Ligar();
            EsperaLigar();
            Segurar();
            Espera(() => Filtros().Count == 1, "segurar");
            _cliente.Dispose();
            Assert.Empty(Filtros());
        }

        [Fact]
        public void Desligar_com_a_imagem_parada_devolve_a_live_e_nao_liga_mais()
        {
            Ligar();
            EsperaLigar();
            Segurar();
            Espera(() => Filtros().Count == 1, "segurar");
            _cliente.Desligar();
            Espera(() => Filtros().IsEmpty, "soltar");
            int ligacoes = _obs.Ligacoes;
            Thread.Sleep(700);
            Assert.Equal(ligacoes, _obs.Ligacoes);
        }

        [Fact]
        public void Obs_que_ainda_esta_abrindo_e_esperado()
        {
            Ligar(muda: o => o.Carregando = true);
            Thread.Sleep(700);
            Assert.True(Agora?.Ligado != true, "disse que ligou antes da hora");
            Segurar(); // a câmera não espera por ele
            Espera(() => !_respostas.IsEmpty, "responder", 400);
            Assert.Equal(RespostaObs.Nao, _respostas.First());
            _obs.Carregando = false;
            EsperaLigar();
            Assert.Equal(new[] { "Câmera PTZ" }, Agora.Fontes.Select(f => f.Nome));
            Assert.Equal(1, _obs.Ligacoes);
        }

        [Fact]
        public void Obs_que_fica_pronto_no_meio_da_lista_nao_perde_a_camera()
        {
            Ligar(muda: o => o.Recusas = 1);
            EsperaLigar();
            Assert.Equal(new[] { "Câmera PTZ" }, Agora.Fontes.Select(f => f.Nome));
        }

        [Fact]
        public void Camera_nova_no_obs_aparece_sozinha()
        {
            Ligar();
            EsperaLigar();
            _obs.Entrada("Celular", @"Iriun Webcam:\\?\root#22image#220000#22{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global");
            _obs.Avisar("InputCreated");
            Espera(() => Agora.Fontes.Any(f => f.Nome == "Celular"), "listar de novo");
        }
    }

    /// <summary>Separada da anterior só para as esperas correrem ao mesmo tempo.</summary>
    public sealed class QuedaDoObsTestes : ComObsDeVerdade
    {
        [Fact]
        public void Obs_que_fecha_e_abre_de_novo_volta_a_ligar_sozinho()
        {
            Ligar("abc123", "abc123");
            EsperaLigar();
            int porta = _obs.Porta;
            for (int vez = 0; vez < 3; vez++)
            {
                _obs.Dispose();
                Espera(() => Agora.Ligado == false && Agora.Problema == "fechado", "perceber que fechou");
                _obs = new ServidorObs("abc123", porta);
                EsperaLigar();
            }
            Assert.InRange(_registro.Count, 1, 12); // conta cada mudança uma vez, e não cada tentativa
        }

        [Fact]
        public void Obs_fechado_avisa_e_liga_quando_abre()
        {
            int porta = ServidorObs.PortaLivre();
            _cliente = Novo();
            _cliente.Ligar("", porta);
            _obs = null;
            for (Stopwatch t = Stopwatch.StartNew(); Agora?.Problema != "fechado" && t.ElapsedMilliseconds < 6000;) Thread.Sleep(10);
            Assert.Equal("fechado", Agora?.Problema);
            _obs = new ServidorObs(null, porta);
            Espera(() => Agora.Ligado, "ligar");
        }
    }

    public sealed class ObsTravadoTestes : ComObsDeVerdade
    {
        [Fact]
        public void A_imagem_fica_parada_o_tempo_que_precisar_sem_encher_a_memoria_do_obs()
        {
            Ligar();
            EsperaLigar();
            Segurar();
            Espera(() => !_respostas.IsEmpty, "segurar");
            for (Stopwatch t = Stopwatch.StartNew(); t.ElapsedMilliseconds < 3500; Thread.Sleep(10)) Assert.True(_obs.Congelada("Câmera PTZ"), $"voltou a andar em {t.ElapsedMilliseconds} ms");
            _cliente.Revelar(null);
            Espera(() => Filtros().IsEmpty, "soltar");
            Assert.InRange(_obs.MaiorAcumulo, 100, 700); // em milésimos de vídeo guardado

            int pedidos = _obs.Pedidos.Count;
            Thread.Sleep(600);
            Assert.DoesNotContain("SetSourceFilterSettings", _obs.Pedidos.Skip(pedidos));
        }

        [Fact]
        public void Obs_travado_no_meio_nao_deixa_ordem_sem_resposta()
        {
            Ligar();
            EsperaLigar();
            _obs.Mudo = true;
            Segurar();
            Espera(() => !_respostas.IsEmpty, "desistir", 4000);
            Assert.Equal(RespostaObs.Nao, _respostas.First());
            _obs.Mudo = false;
            Espera(() => _obs.Ligacoes >= 2 && Agora.Ligado && Filtros().IsEmpty, "ligar de novo e limpar");
        }

        [Fact]
        public void Ordem_sem_ligacao_e_respondida_na_hora()
        {
            _obs = new ServidorObs { Mudo = true };
            _cliente = Novo();
            Segurar();
            Espera(() => !_respostas.IsEmpty, "responder", 1000);
            Assert.Equal(RespostaObs.Nao, _respostas.Single());
            Stopwatch t = Stopwatch.StartNew();
            _cliente.Ligar("", _obs.Porta);
            Thread.Sleep(200);
            _cliente.Dispose(); // no meio da ligação com um OBS travado
            Assert.InRange(t.ElapsedMilliseconds, 0, 2500);
        }
    }
}
