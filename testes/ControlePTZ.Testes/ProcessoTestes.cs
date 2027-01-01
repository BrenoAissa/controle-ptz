using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>Aqui o tempo é de verdade: o motor roda no processo separado, como no uso.</summary>
    public abstract class ComMotorSeparado : IDisposable
    {
        private readonly ConcurrentQueue<Evento> _eventos = new ConcurrentQueue<Evento>();
        private readonly List<string> _registro = new List<string>();
        private protected ClienteMotor _cliente;

        private protected ClienteMotor Ligar()
        {
            _cliente = new ClienteMotor(typeof(Central).Assembly.Location, _eventos.Enqueue, t => { lock (_registro) _registro.Add(t); });
            return _cliente;
        }

        public void Dispose() => _cliente?.Dispose();

        private protected Evento Espera(Func<Evento, bool> qual, int limite, Action enquanto = null)
        {
            Stopwatch relogio = Stopwatch.StartNew();
            while (relogio.ElapsedMilliseconds < limite)
            {
                while (_eventos.TryDequeue(out Evento e)) if (qual(e)) return e;
                enquanto?.Invoke();
                _cliente?.Vigiar();
                Thread.Sleep(20);
            }
            lock (_registro) throw new TimeoutException("Não chegou. Registro: " + string.Join(" | ", _registro));
        }

    }

    /// <summary>Separada da classe seguinte só para as esperas correrem ao mesmo tempo.</summary>
    public sealed class QuedaDoMotorTestes : ComMotorSeparado
    {
        [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr processo);

        [Fact]
        public void Motor_que_morre_volta_sozinho_e_avisa()
        {
            Ligar();
            Espera(e => e.Tipo == "vivo", 8000);
            int antes = _cliente.Pid;
            Process.GetProcessById(antes).Kill();
            Espera(e => e.Tipo == "reinicio", 5000);
            Espera(e => e.Tipo == "vivo", 8000);
            Assert.NotEqual(antes, _cliente.Pid);
        }

        [Fact]
        public void Motor_congelado_pelo_driver_e_trocado()
        {
            Ligar();
            Espera(e => e.Tipo == "vivo", 8000);
            int antes = _cliente.Pid;
            using (Process congelado = Process.GetProcessById(antes))
            {
                NtSuspendProcess(congelado.Handle);
                Espera(e => e.Tipo == "reinicio", 8000, () => _cliente.Mandar(new Pedido { Tipo = "mover", X = 1 }));
                Espera(e => e.Tipo == "vivo", 8000);
                Assert.NotEqual(antes, _cliente.Pid);
                Assert.True(congelado.WaitForExit(3000));
            }
        }
    }

    public sealed class ProcessoTestes : ComMotorSeparado
    {
        private static bool Conectou(Evento e) => e.Tipo == "estado" && e.Estado.Conectada;

        [Fact]
        public void Motor_em_outro_processo_abre_a_camera_e_leva_ao_preset()
        {
            Ligar().Mandar(new Pedido { Tipo = "abrir", Id = "simulada" });
            Assert.Equal("Câmera de treino", Espera(Conectou, 8000).Estado.Nome);
            _cliente.Mandar(new Pedido { Tipo = "ir", Id = "4", Posicao = new Posicao { Pan = 20, Tilt = 5, Zoom = 130 } });
            Evento chegou = Espera(e => e.Tipo == "chegou", 5000);
            Assert.Equal("4", chegou.Id);
            Assert.True(chegou.Certo);
        }

        [Fact]
        public void Fechar_o_painel_encerra_o_motor()
        {
            Ligar();
            Espera(e => e.Tipo == "vivo", 8000);
            using (Process motor = Process.GetProcessById(_cliente.Pid))
            {
                _cliente.Dispose();
                Assert.True(motor.WaitForExit(3000));
            }
        }

        /// <summary>Fila de linhas que só termina quando o teste fecha: o papel do painel.</summary>
        private sealed class Linhas : TextReader
        {
            private readonly BlockingCollection<string> _linhas = new BlockingCollection<string>();
            public void Escrever(Pedido p) => _linhas.Add(Json.Escrever(p));
            public void Fechar() => _linhas.CompleteAdding();
            public override string ReadLine() => _linhas.TryTake(out string l, Timeout.Infinite) ? l : null;
        }

        [Fact]
        public async Task Painel_que_some_no_meio_do_movimento_deixa_a_camera_parada()
        {
            var relogio = Stopwatch.StartNew();
            var tomadas = new Tomadas(() => relogio.ElapsedMilliseconds);
            Tomadas.Aparelho ptz = tomadas.Ligar("PTZ", "usb-1111-2222", () => new CameraSimulada(() => relogio.ElapsedMilliseconds));
            var entrada = new Linhas();
            Task<int> motor = Task.Run(() => ProcessoMotor.Rodar(entrada, TextWriter.Null, tomadas));

            entrada.Escrever(new Pedido { Tipo = "abrir", Id = "auto" });
            Gravadora camera = null;
            bool Girando() => (camera = ptz.Aberta)?.Giros(Eixo.Pan).LastOrDefault()?.Valor > 0;
            // se o computador engasgar entre dois avisos, o motor para a câmera por segurança: os avisos seguem até ela estar girando
            for (int i = 0; i < 60 && !Girando(); i++) { entrada.Escrever(new Pedido { Tipo = "mover", X = 1 }); await Task.Delay(100); }
            Assert.True(Girando());

            entrada.Fechar();
            Assert.Same(motor, await Task.WhenAny(motor, Task.Delay(3000)));
            Assert.Equal(0, camera.Giros(Eixo.Pan).Last().Valor);
        }

        [Fact]
        public void Linha_estragada_nao_derruba_o_motor()
        {
            var saida = new StringWriter();
            var entrada = new StringReader("isto não é JSON\n" + Json.Escrever(new Pedido { Tipo = "listar" }) + "\n");
            ProcessoMotor.Rodar(entrada, saida, new Tomadas(() => 0));
            Assert.Contains("\"Tipo\":\"cameras\"", saida.ToString());
        }
    }

    public class MotorLentoTestes
    {
        [Fact]
        public void Motor_que_avisou_que_pode_demorar_nao_e_trocado_enquanto_abre_a_camera()
        {
            using (var pasta = new PastaTemporaria())
            {
                Directory.CreateDirectory(pasta.Caminho);
                string lento = pasta.De("lento.cmd"); // faz o papel do motor parado quatro segundos dentro do driver
                File.WriteAllText(lento, "@echo off\r\necho {\"Tipo\":\"vivo\"}\r\necho {\"Tipo\":\"demora\"}\r\nping -n 5 127.0.0.1 >nul\r\necho {\"Tipo\":\"estado\"}\r\n");
                var eventos = new ConcurrentQueue<Evento>();
                using (var cliente = new ClienteMotor(lento, eventos.Enqueue, _ => { }))
                {
                    Stopwatch relogio = Stopwatch.StartNew();
                    while (relogio.ElapsedMilliseconds < 9000 && !eventos.Any(e => e.Tipo == "estado" || e.Tipo == "reinicio")) { cliente.Vigiar(); Thread.Sleep(20); }
                }
                Assert.Equal(new[] { "vivo", "estado" }, eventos.Select(e => e.Tipo));
            }
        }
    }

    public class FabricaTestes
    {
        private static ICamera Abrir(string id) => new FabricaCameras(() => 0).Abrir(id);

        [Fact]
        public void Treino_abre_a_camera_simulada() => Assert.Equal("Câmera de treino", Abrir("simulada").Nome);

        [Theory]
        [InlineData("usb:\\\\?\\usb#vid_0000&pid_0000#nada")]
        [InlineData("serial:COM250")]
        [InlineData("serial:COM250:9600")]
        [InlineData("rede:")]
        [InlineData("qualquer coisa")]
        public void Endereco_que_nao_existe_vira_aviso_e_nao_erro_de_programa(string id)
        {
            CameraException erro = Assert.Throws<CameraException>(() => Abrir(id));
            Assert.False(string.IsNullOrWhiteSpace(erro.Message));
        }

        [Fact]
        public void Camera_pela_rede_abre_com_ip_e_porta()
        {
            using (var rede = new CameraDeRede("tcp"))
            using (ICamera camera = Abrir($"rede:127.0.0.1:{rede.Porta}"))
            {
                Assert.True(camera.Recursos.PresetsNaCamera);
                Assert.Equal("VISCA em 127.0.0.1", camera.Nome);
            }
        }

        [Fact]
        public void Camera_de_treino_so_faz_o_que_o_usb_faz()
        {
            using (ICamera camera = Abrir("simulada"))
            {
                Recursos r = camera.Recursos;
                Assert.False(r.Seguir || r.Menu || r.Dormir || r.Recalibrar || r.PresetsNaCamera);
            }
        }

        [Theory]
        [InlineData("rede:camera-da-igreja")]
        [InlineData("rede:192.168.1")]
        [InlineData("rede:192.168.1.300")]
        [InlineData("rede:192.168.1.50:99999")]
        public void Endereco_de_rede_errado_pede_o_ip_sem_tentar_a_rede(string id) =>
            Assert.Equal(FabricaCameras.PedidoDeIp, Assert.Throws<CameraException>(() => Abrir(id)).Message);

        [Fact]
        public void Lista_oferece_o_treino_por_ultimo()
        {
            IList<CameraDisponivel> lista = new FabricaCameras(() => 0).Listar();
            Assert.Equal("simulada", lista.Last().Id);
            Assert.All(lista, c => Assert.False(string.IsNullOrWhiteSpace(c.Nome)));
        }
    }
}
