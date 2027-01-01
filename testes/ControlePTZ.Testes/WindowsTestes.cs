using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using ControlePTZ.Nucleo;
using ControlePTZ.Windows;
using Xunit;

namespace ControlePTZ.Testes
{
    public class WindowsTestes
    {
        /// <summary>AccentPalette do azul de fábrica: três tons claros, o da pessoa, três escuros e um de reserva.</summary>
        private static readonly byte[] Azul =
        {
            0x99, 0xEB, 0xFF, 0, 0x4C, 0xC2, 0xFF, 0, 0x00, 0x91, 0xF8, 0, 0x00, 0x78, 0xD4, 0,
            0x00, 0x67, 0xC0, 0, 0x00, 0x3E, 0x92, 0, 0x00, 0x1A, 0x68, 0, 0xF7, 0x63, 0x0C, 0
        };

        [Fact]
        public void Destaque_usa_os_mesmos_tons_dos_programas_do_Windows()
        {
            var verde = (byte[])Azul.Clone();
            verde[4 * 4] = 0x0F; verde[4 * 4 + 1] = 0x7B; verde[4 * 4 + 2] = 0x0F;
            Assert.Equal(new[] { "#0F7B0F", "#4CC2FF" }, new[] { new Tema(true, verde).DestaqueNoClaro, new Tema(true, verde).DestaqueNoEscuro });
        }

        [Fact]
        public void Sem_a_paleta_do_Windows_fica_o_azul_de_fabrica()
        {
            foreach (byte[] ruim in new[] { null, new byte[0], new byte[7] })
                Assert.Equal(new[] { "#0067C0", "#4CC2FF" }, new[] { new Tema(false, ruim).DestaqueNoClaro, new Tema(false, ruim).DestaqueNoEscuro });
        }

        [Fact]
        public void Fundo_da_janela_segue_o_tema()
        {
            Assert.Equal(0xF3, new Tema(true, Azul).Fundo.R);
            Assert.Equal(0x20, new Tema(false, Azul).Fundo.R);
        }

        [Fact]
        public void Barra_de_titulo_mostra_a_versao()
        {
            using (var pasta = new PastaTemporaria())
            {
                var registro = new Registro(pasta.Caminho);
                var regente = new Regente(pasta.Caminho, registro); // sem Comecar: nenhum processo nem thread para encerrar
                using (var janela = new Janela(regente, null, new Armazem(pasta.Caminho), registro, pasta.Caminho))
                    Assert.Equal("Controle PTZ " + typeof(Janela).Assembly.GetName().Version.ToString(3), janela.Text);
            }
        }

        [Fact]
        public void No_modo_compacto_a_janela_encolhe_e_cada_tamanho_volta_para_o_seu_lugar()
        {
            using (var pasta = new PastaTemporaria())
            {
                var registro = new Registro(pasta.Caminho);
                Janela Abrir() => new Janela(new Regente(pasta.Caminho, registro), null, new Armazem(pasta.Caminho), registro, pasta.Caminho);
                var grande = new Rectangle(50, 40, 430, 600);
                new Armazem(pasta.Caminho).Gravar("janela", new LugarDaJanela { X = 50, Y = 40, Largura = 430, Altura = 600 }); // como a 1.2 guardava
                using (Janela janela = Abrir())
                {
                    Assert.Equal(grande, janela.Bounds);
                    janela.Encolher(true);
                    Assert.True(janela.Width < 340 && janela.Height < 260, janela.Bounds.ToString());
                    Assert.Equal(new Point(grande.Right, grande.Top), new Point(janela.Right, janela.Top)); // no mesmo canto

                    janela.Bounds = new Rectangle(300, 200, 360, 280); // a pessoa arrasta e estica
                    janela.Encolher(false);
                    Assert.Equal(grande, janela.Bounds);
                    janela.Encolher(true);
                    Assert.Equal(new Rectangle(300, 200, 360, 280), janela.Bounds);
                    janela.GuardarLugar();
                }
                using (Janela janela = Abrir())
                {
                    Assert.Equal(new Rectangle(300, 200, 360, 280), janela.Bounds);
                    janela.Encolher(false);
                    Assert.Equal(grande, janela.Bounds);
                }
            }
        }

        [Fact]
        public void Quem_ja_ligou_o_programa_ao_obs_grava_e_a_captura_aparece_na_tecla()
        {
            using (var pasta = new PastaTemporaria())
            using (var obs = new ServidorObs())
            {
                Directory.CreateDirectory(pasta.Caminho);
                File.WriteAllText(pasta.De("config.json"), "{\"Camera\":\"simulada\",\"Obs\":{\"Senha\":\"\",\"Porta\":" + obs.Porta + ",\"Segura\":true,\"Fonte\":null,\"Folga\":1}}"); // como a 1.5 guardava
                EstadoPainel tela = null;
                using (var regente = new Regente(pasta.Caminho, new Registro(pasta.Caminho)))
                {
                    void Espera(System.Func<bool> pronto, string oQue)
                    {
                        for (Stopwatch t = Stopwatch.StartNew(); !pronto(); Thread.Sleep(20)) Assert.True(t.ElapsedMilliseconds < 8000, "não aconteceu: " + oQue);
                    }
                    regente.Mudou += (estado, json) => tela = estado;
                    regente.Comecar();
                    Espera(() => tela?.Camera?.Conectada == true && tela.Obs.Ligado, "abrir a câmera e ligar ao OBS");
                    foreach (Tecla k in new[] { Tecla.Dividir, Tecla.N1 }) { regente.Postar(c => c.Tecla(k, true)); regente.Postar(c => c.Tecla(k, false)); }
                    Espera(() => tela.Teclas[1].Foto != null, "a captura aparecer");
                    byte[] foto = new Armazem(pasta.Caminho).LerFoto(tela.Teclas[1].Foto);
                    Assert.Equal("foto de Câmera PTZ", System.Text.Encoding.UTF8.GetString(foto).Trim());
                }
                Assert.Equal(new[] { "GetInputList", "GetInputSettings", "GetSourceScreenshot" }, obs.Pedidos.Distinct().OrderBy(p => p)); // só lê: nada na live muda
            }
        }

        [Fact]
        public void Janela_ocupada_se_arruma_pelo_ultimo_estado()
        {
            using (var pasta = new PastaTemporaria())
            {
                var registro = new Registro(pasta.Caminho);
                using (var janela = new Janela(new Regente(pasta.Caminho, registro), null, new Armazem(pasta.Caminho), registro, pasta.Caminho))
                {
                    Assert.NotEqual(System.IntPtr.Zero, janela.Handle);
                    janela.AoMudar(new EstadoPainel { Compacto = true }, "{}");
                    janela.AoMudar(new EstadoPainel(), "{}"); // chega antes de ela atender o primeiro
                    Application.DoEvents();
                    Assert.False(janela.TopMost);
                    Assert.True(janela.Width > 340, janela.Bounds.ToString());
                }
            }
        }

        [Fact]
        public void Programa_de_outra_conta_do_Windows_tambem_esconde_as_teclas()
        {
            Process[] doSistema = Process.GetProcessesByName("csrss");
            Assert.NotEmpty(doSistema);
            foreach (Process p in doSistema) Assert.True(Nativo.Elevado((uint)p.Id));
        }
    }
}
