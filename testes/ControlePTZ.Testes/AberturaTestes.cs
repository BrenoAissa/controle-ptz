using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ControlePTZ.Nucleo;
using ControlePTZ.Windows;
using Microsoft.CSharp;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>O que acontece ao abrir o programa: o OBS vem junto, se a pessoa quiser, e um recado se saiu versão nova.</summary>
    public class AberturaTestes
    {
        [Fact]
        public void O_botao_abre_o_obs()
        {
            using (var c = new Culto())
            {
                c.A.Tela("obsAbrir");
                Assert.Equal(new[] { true }, c.Obs.Aberturas);
                Assert.Equal("Abrindo o OBS…", c.A.Mensagem);
                c.A.Central.Avisar("Não achei o OBS neste computador.");
                Assert.Equal("Não achei o OBS neste computador.", c.A.Mensagem);
            }
        }

        [Fact]
        public void Quem_mandou_abrir_ve_quando_o_obs_liga()
        {
            using (var c = new Culto())
            {
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                c.A.Tela("obsAbrir"); c.A.Esperar(9000);
                Assert.Equal("Abrindo o OBS…", c.A.Mensagem);
                c.Obs.Contar();
                Assert.Equal("OBS ligado", c.A.Mensagem);
            }
        }

        [Fact]
        public void Abrir_o_obs_junto_fica_guardado_ate_a_pessoa_desligar()
        {
            using (var c = new Culto())
            {
                Assert.False(c.A.Tela().Obs.Junto);
                c.A.Tela("obsJunto"); c.A.Esperar(200);
                Assert.True(c.A.Tela().Obs.Junto);
                Assert.Empty(c.Obs.Aberturas);
                c.A.Abrir();
                Assert.Equal(new[] { false }, c.Obs.Aberturas); // ninguém clicou: se ele já estiver aberto, não há o que dizer
                c.A.Tela("obsJunto"); c.A.Esperar(200);
                c.A.Abrir();
                Assert.Single(c.Obs.Aberturas);
            }
        }

        [Fact]
        public void Versao_nova_aparece_ate_a_pessoa_dispensar()
        {
            using (var a = new Aplicativo())
            {
                Assert.Null(a.Tela().VersaoNova);
                a.Central.SaiuVersao("9.1.0");
                Assert.Equal("9.1.0", a.Tela().VersaoNova);
                a.Abrir(); a.Central.SaiuVersao("9.1.0");
                Assert.Equal("9.1.0", a.Tela().VersaoNova); // não dispensou: volta na próxima abertura
                a.Tela("versaoNao"); a.Esperar(200);
                Assert.Null(a.Tela().VersaoNova);
                a.Abrir(); a.Central.SaiuVersao("9.1.0");
                Assert.Null(a.Tela().VersaoNova);
                a.Central.SaiuVersao("9.2.0");
                Assert.Equal("9.2.0", a.Tela().VersaoNova);
            }
        }

        [Theory]
        [InlineData("1.4.1", "1.4.0", true)]
        [InlineData("1.10.0", "1.9.2", true)]
        [InlineData("1.4.0", "1.4.0", false)]
        [InlineData("1.3.0", "1.4.0", false)]
        [InlineData(null, "1.4.0", false)]
        [InlineData("teste", "1.4.0", false)]
        public void So_avisa_de_versao_mais_nova(string publicada, string nossa, bool avisa) => Assert.Equal(avisa, VersaoNova.EMaisNova(publicada, nossa));

        /// <summary>Responde uma vez o que um site responderia, e guarda o que perguntaram.</summary>
        private static string Perguntar(string resposta, out string pergunta)
        {
            var escuta = new TcpListener(IPAddress.Loopback, 0);
            escuta.Start();
            var ouvida = Task.Run(() =>
            {
                using (TcpClient c = escuta.AcceptTcpClient())
                {
                    var lido = new StringBuilder();
                    var parte = new byte[4096];
                    while (!lido.ToString().Contains("\r\n\r\n")) lido.Append(Encoding.ASCII.GetString(parte, 0, c.GetStream().Read(parte, 0, parte.Length)));
                    byte[] dados = Encoding.UTF8.GetBytes(resposta);
                    c.GetStream().Write(dados, 0, dados.Length);
                    return lido.ToString();
                }
            });
            string versao = VersaoNova.Perguntar($"http://127.0.0.1:{((IPEndPoint)escuta.LocalEndpoint).Port}/latest");
            pergunta = ouvida.Wait(3000) ? ouvida.Result : "ninguém perguntou";
            escuta.Stop();
            return versao;
        }

        private static string Site(string corpo, string estado = "200 OK") => $"HTTP/1.1 {estado}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(corpo)}\r\nConnection: close\r\n\r\n{corpo}";

        [Fact]
        public void Le_a_versao_publicada_sem_contar_nada_de_quem_pergunta()
        {
            Assert.Equal("1.5.0", Perguntar(Site("{\"url\":\"x\",\"tag_name\": \"v1.5.0\",\"body\":\"Novidades: ç ã\"}"), out string pergunta));
            Assert.Contains("User-Agent: ControlePTZ\r\n", pergunta);
            Assert.DoesNotContain(Environment.UserName, pergunta, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.MachineName, pergunta, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData("{\"message\":\"API rate limit exceeded\"}", "403 Forbidden")]
        [InlineData("{\"tag_name\":\"<b>9</b>\"}", "200 OK")]
        [InlineData("<html>entre na rede do hotel</html>", "200 OK")]
        public void Resposta_estranha_nao_vira_aviso(string corpo, string estado) => Assert.Null(Perguntar(Site(corpo, estado), out _));

        [Fact]
        public void Sem_internet_nao_ha_aviso_nem_erro() => Assert.Null(VersaoNova.Perguntar($"http://127.0.0.1:{ServidorObs.PortaLivre()}/latest"));

        /// <summary>Um obs64.exe de mentira, que anota de que pasta foi aberto e fica aberto por um segundo.</summary>
        private static string ObsInstalado(string pasta)
        {
            string onde = Path.Combine(pasta, @"bin\64bit\obs64.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(onde));
            using (var compilador = new CSharpCodeProvider())
            {
                CompilerResults r = compilador.CompileAssemblyFromSource(new CompilerParameters(new string[0], onde) { GenerateExecutable = true, CompilerOptions = "/target:winexe" },
                    "class P{static void Main(){System.IO.File.WriteAllText(System.AppDomain.CurrentDomain.BaseDirectory+\"abriu.txt\",System.Environment.CurrentDirectory);System.Threading.Thread.Sleep(1000);}}");
                Assert.False(r.Errors.HasErrors);
            }
            return onde;
        }

        [Fact]
        public void Abre_o_obs_de_dentro_da_pasta_dele_e_nao_abre_dois()
        {
            using (var pasta = new PastaTemporaria())
            {
                string onde = ObsInstalado(pasta.Caminho), prova = Path.Combine(Path.GetDirectoryName(onde), "abriu.txt");
                Assert.Null(ProgramaObs.Abrir(new[] { Path.Combine(pasta.Caminho, "nao-existe.exe"), onde }, true));
                for (Stopwatch t = Stopwatch.StartNew(); !File.Exists(prova) && t.ElapsedMilliseconds < 5000;) Thread.Sleep(20);
                Thread.Sleep(50);
                Assert.Equal(Path.GetDirectoryName(onde), File.ReadAllText(prova)); // fora dela, o OBS não acha os próprios arquivos

                Assert.Equal("O OBS já está aberto. Falta ativar o servidor WebSocket nele.", ProgramaObs.Abrir(new[] { onde }, true));
                Assert.Null(ProgramaObs.Abrir(new[] { onde }, false));
                foreach (Process p in Process.GetProcessesByName("obs64")) using (p) p.WaitForExit(5000);
                Assert.Equal("Não achei o OBS neste computador.", ProgramaObs.Abrir(new[] { Path.Combine(pasta.Caminho, "nao-existe.exe") }, true));
            }
        }
    }
}
