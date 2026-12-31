using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using ControlePTZ.Motor;
using ControlePTZ.Motor.Visca;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>
    /// Câmera de rede imitada: entende os bytes dos manuais da Zowietek e da FoMaKo e responde como eles descrevem.
    /// </summary>
    internal sealed class CameraDeRede : IDisposable
    {
        private readonly TcpListener _tcp;
        private readonly UdpClient _udp;
        private readonly bool _comCabecalho;
        private volatile bool _fim;
        public readonly List<string> Recebidos = new List<string>();
        public int Pan, Tilt, Zoom = 0x0400, Foco = 0x0200, Brilho = 7;
        public bool FocoAuto = true, Contraluz, Ligada = true, Muda;
        public Func<string, bool> Recusa = _ => false;
        public int Porta { get; }

        public CameraDeRede(string tipo)
        {
            _comCabecalho = tipo == "sony";
            if (tipo == "tcp")
            {
                _tcp = new TcpListener(IPAddress.Loopback, 0);
                _tcp.Start();
                Porta = ((IPEndPoint)_tcp.LocalEndpoint).Port;
                new Thread(AtenderTcp) { IsBackground = true }.Start();
            }
            else
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                Porta = ((IPEndPoint)_udp.Client.LocalEndPoint).Port;
                new Thread(AtenderUdp) { IsBackground = true }.Start();
            }
        }

        public string[] Comandos { get { lock (Recebidos) return Recebidos.Where(r => !r.StartsWith("81 09")).ToArray(); } }

        public void EsperarComandos(int quantos)
        {
            for (int i = 0; i < 100 && Comandos.Length < quantos; i++) Thread.Sleep(10);
        }

        private void AtenderTcp()
        {
            while (!_fim)
            {
                try
                {
                    using (TcpClient cliente = _tcp.AcceptTcpClient())
                    {
                        NetworkStream s = cliente.GetStream();
                        var pacote = new List<byte>();
                        for (int b; (b = s.ReadByte()) >= 0;)
                        {
                            pacote.Add((byte)b);
                            if (b != 0xFF) continue;
                            foreach (byte[] r in Responder(pacote.ToArray())) s.Write(r, 0, r.Length);
                            pacote.Clear();
                        }
                    }
                }
                catch (Exception) { if (_fim) return; }
            }
        }

        private void AtenderUdp()
        {
            var de = new IPEndPoint(IPAddress.Any, 0);
            while (!_fim)
            {
                try
                {
                    byte[] dados = _udp.Receive(ref de);
                    byte[] cabecalho = null;
                    if (_comCabecalho)
                    {
                        if (dados.Length < 9 || dados[0] != 0x01 || dados[2] * 256 + dados[3] != dados.Length - 8) continue;
                        cabecalho = dados.Take(8).ToArray();
                        dados = dados.Skip(8).ToArray();
                    }
                    else if (dados[0] != 0x81) continue;
                    foreach (byte[] r in Responder(dados))
                    {
                        byte[] saida = r;
                        if (cabecalho != null)
                        {
                            cabecalho[0] = 0x01; cabecalho[1] = 0x11; cabecalho[2] = 0; cabecalho[3] = (byte)r.Length;
                            saida = cabecalho.Concat(r).ToArray();
                        }
                        _udp.Send(saida, saida.Length, de);
                    }
                }
                catch (Exception) { if (_fim) return; }
            }
        }

        private IEnumerable<byte[]> Responder(byte[] p)
        {
            string texto = string.Join(" ", p.Select(b => b.ToString("X2")));
            lock (Recebidos) Recebidos.Add(texto);
            if (Muda) yield break;
            if (p[1] == 0x09)
            {
                byte[] dados = Consulta(texto);
                yield return dados == null ? new byte[] { 0x90, 0x60, 0x02, 0xFF } : new byte[] { 0x90, 0x50 }.Concat(dados).Concat(new byte[] { 0xFF }).ToArray();
                yield break;
            }
            if (Recusa(texto)) { yield return new byte[] { 0x90, 0x60, 0x02, 0xFF }; yield break; }
            if (texto.StartsWith("81 01 04 47")) Zoom = Juntar(p, 4);
            if (texto.StartsWith("81 01 04 48")) Foco = Juntar(p, 4);
            if (texto.StartsWith("81 01 04 A1")) Brilho = p[6] * 16 + p[7];
            if (texto.StartsWith("81 01 04 38")) FocoAuto = p[4] == 2;
            if (texto.StartsWith("81 01 04 33")) Contraluz = p[4] == 2;
            if (texto.StartsWith("81 01 06 02")) { Pan = (short)Juntar(p, 6); Tilt = (short)Juntar(p, 10); }
            yield return new byte[] { 0x90, 0x41, 0xFF };
            yield return new byte[] { 0x90, 0x51, 0xFF };
        }

        private byte[] Consulta(string texto)
        {
            switch (texto)
            {
                case "81 09 00 02 FF": return new byte[] { 0x00, 0x20, 0x05, 0x11, 0x01, 0x00, 0x02 };
                case "81 09 06 12 FF": return Separar(Pan).Concat(Separar(Tilt)).ToArray();
                case "81 09 04 47 FF": return Separar(Zoom);
                case "81 09 04 48 FF": return Separar(Foco);
                case "81 09 04 38 FF": return new[] { (byte)(FocoAuto ? 2 : 3) };
                case "81 09 04 33 FF": return new[] { (byte)(Contraluz ? 2 : 3) };
                case "81 09 04 A1 FF": return new byte[] { 0, 0, (byte)(Brilho >> 4), (byte)(Brilho & 15) };
                case "81 09 04 00 FF": return new[] { (byte)(Ligada ? 2 : 3) };
                default: return null;
            }
        }

        private static byte[] Separar(int v) => new[] { (byte)(v >> 12 & 15), (byte)(v >> 8 & 15), (byte)(v >> 4 & 15), (byte)(v & 15) };
        private static int Juntar(byte[] p, int i) => p[i] << 12 | p[i + 1] << 8 | p[i + 2] << 4 | p[i + 3];
        public void Dispose() { _fim = true; _tcp?.Stop(); _udp?.Close(); }
    }

    public class ViscaTestes
    {
        internal static CameraVisca Conectar(CameraDeRede rede) => new CameraVisca(LinhaVisca.PelaRede("127.0.0.1", rede.Porta, 400));

        private static string[] Mandar(Action<CameraVisca> acao, int quantos = 1)
        {
            using (var rede = new CameraDeRede("tcp"))
            using (CameraVisca camera = Conectar(rede))
            {
                acao(camera);
                rede.EsperarComandos(quantos);
                return rede.Comandos;
            }
        }

        public static IEnumerable<object[]> Bytes()
        {
            object[] Caso(string bytes, Action<CameraVisca> acao) => new object[] { bytes, acao };
            yield return Caso("81 01 06 01 18 01 02 03 FF", c => c.Girar(Eixo.Pan, 24));
            yield return Caso("81 01 06 01 05 01 01 03 FF", c => c.Girar(Eixo.Pan, -5));
            yield return Caso("81 01 06 01 01 14 03 01 FF", c => c.Girar(Eixo.Tilt, 20));
            yield return Caso("81 01 06 01 01 03 03 02 FF", c => c.Girar(Eixo.Tilt, -3));
            yield return Caso("81 01 04 07 27 FF", c => c.Girar(Eixo.Zoom, 8));
            yield return Caso("81 01 04 07 30 FF", c => c.Girar(Eixo.Zoom, -1));
            yield return Caso("81 01 04 07 00 FF", c => c.Girar(Eixo.Zoom, 0));
            yield return Caso("81 01 04 47 01 02 03 04 FF", c => c.Apontar(Eixo.Zoom, 0x1234));
            yield return Caso("81 01 04 38 02 FF", c => c.FocoAutomatico(true));
            yield return Caso("81 01 04 38 03 FF", c => c.FocoAutomatico(false));
            yield return Caso("81 01 04 3F 01 03 FF", c => c.Memoria(true, 3));
            yield return Caso("81 01 04 3F 02 09 FF", c => c.Memoria(false, 9));
            yield return Caso("81 01 04 33 02 FF", c => c.Ajustar(Ajuste.Contraluz, 1));
            yield return Caso("81 01 04 33 03 FF", c => c.Ajustar(Ajuste.Contraluz, 0));
            yield return Caso("81 01 04 A1 00 00 00 0A FF", c => c.Ajustar(Ajuste.Brilho, 10));
            yield return Caso("81 01 04 A2 00 00 00 08 FF", c => c.Ajustar(Ajuste.Contraste, 8));
            yield return Caso("81 01 04 49 00 00 00 05 FF", c => c.Ajustar(Ajuste.Saturacao, 5));
            yield return Caso("81 01 06 04 FF", c => c.Centro());
            yield return Caso("81 01 06 05 FF", c => c.Funcao(Funcao.Recalibrar, true));
            yield return Caso("81 01 04 00 03 FF", c => c.Funcao(Funcao.Dormir, true));
            yield return Caso("81 01 04 00 02 FF", c => c.Funcao(Funcao.Dormir, false));
            yield return Caso("81 0A 01 32 00 00 02 01 FF", c => c.Funcao(Funcao.Seguir, true));
        }

        [Theory]
        [MemberData(nameof(Bytes))]
        public void Cada_acao_vira_os_bytes_do_manual(string bytes, object acao)
        {
            Assert.Equal(new[] { bytes }, Mandar((Action<CameraVisca>)acao));
        }

        [Fact]
        public void Diagonal_vai_em_um_comando_e_soltar_um_eixo_mantem_o_outro()
        {
            string[] comandos = Mandar(c => { c.Girar(Eixo.Pan, 10); c.Girar(Eixo.Tilt, 6); c.Girar(Eixo.Pan, 0); c.Girar(Eixo.Tilt, 0); }, 4);
            Assert.Equal(new[]
            {
                "81 01 06 01 0A 01 02 03 FF",
                "81 01 06 01 0A 06 02 01 FF",
                "81 01 06 01 01 06 03 01 FF",
                "81 01 06 01 01 01 03 03 FF"
            }, comandos);
        }

        [Theory]
        [InlineData("tcp")]
        [InlineData("udp")]
        [InlineData("sony")]
        public void Descobre_sozinho_como_a_camera_conversa_e_le_a_posicao(string tipo)
        {
            using (var rede = new CameraDeRede(tipo) { Pan = -1200, Tilt = 300, Zoom = 0x2345 })
            using (CameraVisca camera = Conectar(rede))
            {
                Assert.Equal(-1200, camera.Ler(Eixo.Pan));
                Assert.Equal(300, camera.Ler(Eixo.Tilt));
                Assert.Equal(0x2345, camera.Ler(Eixo.Zoom));
                Assert.True(camera.LerFocoAutomatico());
                Assert.Equal(7, camera.LerAjuste(Ajuste.Brilho));
                Assert.True(camera.Viva());
            }
        }

        [Fact]
        public void Posicao_absoluta_leva_os_dois_eixos_com_sinal()
        {
            using (var rede = new CameraDeRede("tcp") { Pan = 0, Tilt = -100 })
            using (CameraVisca camera = Conectar(rede))
            {
                camera.Apontar(Eixo.Pan, -500);
                rede.EsperarComandos(1);
                Assert.Equal(-500, camera.Ler(Eixo.Pan));
                Assert.Equal(-100, camera.Ler(Eixo.Tilt));
                camera.Apontar(Eixo.Tilt, 250);
                rede.EsperarComandos(2);
                Assert.Equal(-500, camera.Ler(Eixo.Pan));
                Assert.Equal(250, camera.Ler(Eixo.Tilt));
            }
        }

        [Fact]
        public void Menu_tenta_a_forma_seguinte_quando_a_camera_recusa()
        {
            using (var rede = new CameraDeRede("tcp") { Recusa = t => t.StartsWith("81 01 04 06 06") })
            using (CameraVisca camera = Conectar(rede))
            {
                camera.Funcao(Funcao.Menu, true);
                Assert.Equal(new[] { "81 01 04 06 06 02 FF", "81 01 06 06 02 FF" }, rede.Comandos);
            }
        }

        [Fact]
        public void Parar_de_seguir_nao_liga_de_novo_em_camera_que_aceitou()
        {
            // Nas duas marcas o mesmo código quer dizer coisas opostas, então o segundo só vai se o primeiro for recusado.
            Assert.Equal(new[] { "81 0A 01 32 00 00 03 00 FF" }, Mandar(c => c.Funcao(Funcao.Seguir, false)));
        }

        [Fact]
        public void Endereco_sem_camera_da_erro_em_portugues()
        {
            var ouvinte = new TcpListener(IPAddress.Loopback, 0);
            ouvinte.Start();
            int livre = ((IPEndPoint)ouvinte.LocalEndpoint).Port;
            ouvinte.Stop();
            var erro = Assert.Throws<CameraException>(() => LinhaVisca.PelaRede("127.0.0.1", livre, 150));
            Assert.Contains("não respondeu", erro.Message);
        }
    }

    /// <summary>Separada da classe anterior só para as esperas correrem ao mesmo tempo.</summary>
    public class QuedaDaRedeTestes
    {
        private static CameraVisca Conectar(CameraDeRede rede) => ViscaTestes.Conectar(rede);

        [Fact]
        public void Camera_que_sumiu_da_rede_deixa_de_estar_viva_sem_derrubar_o_motor()
        {
            using (var rede = new CameraDeRede("udp"))
            using (CameraVisca camera = Conectar(rede))
            {
                rede.Dispose();
                Assert.False(camera.Viva() && camera.Viva() && camera.Viva());
            }
        }

        [Fact]
        public void Camera_que_parou_de_responder_deixa_de_estar_viva()
        {
            using (var rede = new CameraDeRede("udp"))
            using (CameraVisca camera = Conectar(rede))
            {
                rede.Muda = true;
                Assert.False(camera.Viva() && camera.Viva() && camera.Viva());
            }
        }
    }
}
