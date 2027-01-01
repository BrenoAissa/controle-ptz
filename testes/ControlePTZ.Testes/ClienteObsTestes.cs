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
    /// saudação com desafio, senha, lista de entradas, imagem de uma fonte e os códigos de erro.
    /// </summary>
    internal sealed class ServidorObs : IDisposable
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
        public int Ligacoes;
        public readonly ConcurrentDictionary<string, string> Entradas = new ConcurrentDictionary<string, string>();
        public readonly ConcurrentQueue<string> Pedidos = new ConcurrentQueue<string>();
        /// <summary>A câmera não está mandando imagem, e a foto dela sai toda preta: um JPEG de quase nada.</summary>
        public volatile bool Escura;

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

        public void Entrada(string nome, string aparelho) => Entradas[nome] = aparelho;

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
                string extra = Carregando ? "" : Responder(tipo, pedido ?? new Dictionary<string, object>(), out codigo);
                Mandar(rede, $"{{\"op\":7,\"d\":{{\"requestType\":\"{tipo}\",\"requestId\":\"{d["requestId"]}\",\"requestStatus\":{{\"result\":{(codigo == 100 ? "true" : "false")},\"code\":{codigo}}}{extra}}}}}");
            }
        }

        /// <summary>Quem está ligado e as categorias de aviso que assinou.</summary>
        private readonly List<KeyValuePair<NetworkStream, int>> _prontos = new List<KeyValuePair<NetworkStream, int>>();

        private static int Categoria(string evento) => evento.StartsWith("CurrentSceneCollection") ? 1 << 1 : 1 << 3;

        /// <summary>O OBS conta alguma coisa por conta própria, a quem assinou a categoria dela.</summary>
        public void Avisar(string evento)
        {
            lock (_tranca) foreach (NetworkStream rede in _prontos.Where(p => (p.Value & Categoria(evento)) != 0).Select(p => p.Key)) try { Mandar(rede, $"{{\"op\":5,\"d\":{{\"eventType\":\"{evento}\",\"eventIntent\":8,\"eventData\":{{}}}}}}"); } catch (Exception e) when (e is IOException || e is ObjectDisposedException) { }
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
                case "GetSourceScreenshot":
                    if (!Entradas.ContainsKey(De("sourceName"))) { codigo = 600; return ""; }
                    Assert.Equal("jpg", De("imageFormat"));
                    return ",\"responseData\":{\"imageData\":\"data:image/jpg;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(("foto de " + De("sourceName")).PadRight(Escura ? 900 : 9000))) + "\"}";
                default: codigo = 204; return "";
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
        /// <summary>O nome pedido e a imagem que veio.</summary>
        private protected readonly ConcurrentQueue<KeyValuePair<string, string>> _fotos = new ConcurrentQueue<KeyValuePair<string, string>>();
        private protected readonly ConcurrentQueue<string> _registro = new ConcurrentQueue<string>();
        private protected ServidorObs _obs;
        private protected ClienteObs _cliente;

        private protected ClienteObs Ligar(string senha = "", string doObs = null)
        {
            _obs = new ServidorObs(doObs);
            Abrir().Ligar(senha, _obs.Porta);
            return _cliente;
        }

        private protected ClienteObs Abrir() => _cliente = new ClienteObs(_estados.Enqueue,
            (nome, foto) => _fotos.Enqueue(new KeyValuePair<string, string>(nome, Encoding.UTF8.GetString(foto).Trim())), _registro.Enqueue, entreTentativas: 200);

        public void Dispose() { _cliente?.Dispose(); _obs?.Dispose(); }

        private protected void Espera(Func<bool> pronto, string oQue, int limite = 5000)
        {
            for (Stopwatch t = Stopwatch.StartNew(); !pronto(); Thread.Sleep(5))
                if (t.ElapsedMilliseconds > limite) throw new TimeoutException($"Não aconteceu: {oQue}. Registro: {string.Join(" | ", _registro)}. Pedidos: {string.Join(", ", _obs.Pedidos)}");
        }

        private protected EstadoObs Agora => _estados.LastOrDefault();
        private protected void EsperaLigar() => Espera(() => Agora?.Ligado == true, "ligar");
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
        public void Fotografa_so_a_camera_e_devolve_com_o_nome_pedido()
        {
            Ligar();
            _obs.Entrada("Celular", null);
            EsperaLigar();
            _cliente.Fotografar("Câmera PTZ", "4");
            Espera(() => !_fotos.IsEmpty, "fotografar");
            Assert.Equal(new KeyValuePair<string, string>("4", "foto de Câmera PTZ"), _fotos.Single());
        }

        [Fact]
        public void Camera_que_sumiu_do_obs_ou_sem_imagem_nao_vira_foto()
        {
            Ligar();
            EsperaLigar();
            _cliente.Fotografar("Não existe", "5");
            _obs.Escura = true;
            _cliente.Fotografar("Câmera PTZ", "6");
            Espera(() => _obs.Pedidos.Count(p => p == "GetSourceScreenshot") == 2, "pedir as duas");
            Thread.Sleep(200);
            Assert.Empty(_fotos);
            Assert.True(Agora.Ligado);
        }

        [Fact]
        public void A_foto_sai_rapido()
        {
            Ligar();
            EsperaLigar();
            var tempos = new List<long>();
            for (int i = 1; i <= 20; i++)
            {
                Stopwatch t = Stopwatch.StartNew();
                _cliente.Fotografar("Câmera PTZ", "1");
                Espera(() => _fotos.Count == i, "fotografar");
                tempos.Add(t.ElapsedMilliseconds);
            }
            Assert.InRange(tempos.OrderBy(t => t).ElementAt(10), 0, 60);
        }

        [Fact]
        public void Desligar_nao_liga_mais()
        {
            Ligar();
            EsperaLigar();
            _cliente.Desligar();
            Thread.Sleep(900);
            Assert.Equal(1, _obs.Ligacoes);
        }

        [Fact]
        public void Obs_que_ainda_esta_abrindo_liga_sozinho_quando_fica_pronto()
        {
            _obs = new ServidorObs { Carregando = true };
            Abrir().Ligar("", _obs.Porta);
            Thread.Sleep(700);
            Assert.False(Agora?.Ligado == true, "disse que ligou antes da hora");
            _obs.Carregando = false;
            EsperaLigar();
            Assert.Equal(new[] { "Câmera PTZ" }, Agora.Fontes.Select(f => f.Nome));
        }

        [Fact]
        public void Trocar_a_colecao_de_cenas_no_obs_atualiza_as_cameras()
        {
            Ligar();
            EsperaLigar();
            _obs.Carregando = true; // no meio da troca, o OBS não conta o que mudou
            _obs.Entradas.TryRemove("Câmera PTZ", out string aparelho);
            _obs.Entrada("PTZ do casamento", aparelho);
            _obs.Carregando = false;
            _obs.Avisar("CurrentSceneCollectionChanged");
            Espera(() => Agora.Fontes.Select(f => f.Nome).SequenceEqual(new[] { "PTZ do casamento" }), "ver as câmeras da outra coleção");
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
            Abrir().Ligar("", porta);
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
        public void Obs_ocupado_por_alguns_segundos_nao_derruba_a_ligacao()
        {
            Ligar();
            EsperaLigar();
            _obs.Mudo = true;
            _cliente.Fotografar("Câmera PTZ", "4");
            Thread.Sleep(2500);
            _obs.Mudo = false;
            Espera(() => !_fotos.IsEmpty, "fotografar depois do engasgo");
            Assert.Equal(1, _obs.Ligacoes);
        }

        [Fact]
        public void Foto_pedida_com_o_obs_travado_nao_sai_mais_tarde()
        {
            Ligar();
            EsperaLigar();
            _obs.Mudo = true;
            _cliente.Fotografar("Câmera PTZ", "4");
            _cliente.Fotografar("Câmera PTZ", "5");
            Espera(() => Agora.Problema == "fechado", "desistir", 9000);
            _obs.Mudo = false;
            Espera(() => _obs.Ligacoes >= 2 && Agora.Ligado, "ligar de novo");
            Thread.Sleep(300);
            Assert.Empty(_fotos); // a câmera já pode estar em outro lugar
        }

        [Fact]
        public void Foto_pedida_sem_ligacao_e_esquecida()
        {
            _obs = new ServidorObs();
            Abrir().Fotografar("Câmera PTZ", "4");
            Thread.Sleep(100);
            _cliente.Ligar("", _obs.Porta);
            EsperaLigar();
            Thread.Sleep(300);
            Assert.Empty(_fotos);
        }

        [Fact]
        public void Fechar_o_programa_nao_espera_um_obs_travado()
        {
            _obs = new ServidorObs { Mudo = true };
            Stopwatch t = Stopwatch.StartNew();
            Abrir().Ligar("", _obs.Porta);
            Thread.Sleep(200);
            _cliente.Dispose(); // no meio da ligação
            Assert.InRange(t.ElapsedMilliseconds, 0, 2500);
        }
    }
}
