using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>O que acontece ao abrir o programa: o que outra versão guardou e o recado de que saiu uma nova.</summary>
    public class AberturaTestes
    {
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
        public void Sem_internet_nao_ha_aviso_nem_erro()
        {
            var vaga = new TcpListener(IPAddress.Loopback, 0);
            vaga.Start();
            int porta = ((IPEndPoint)vaga.LocalEndpoint).Port;
            vaga.Stop(); // ninguém responde nesta porta
            Assert.Null(VersaoNova.Perguntar($"http://127.0.0.1:{porta}/latest"));
        }

        [Fact]
        public void O_que_a_1_4_guardou_continua_valendo_com_as_capturas()
        {
            using (var pasta = new PastaTemporaria())
            {
                string fotos = Path.Combine(pasta.Caminho, "fotos");
                Directory.CreateDirectory(fotos);
                File.WriteAllText(Path.Combine(fotos, "usb-1111-2222-4.jpg"), "uma pessoa no palco");
                File.WriteAllText(Path.Combine(pasta.Caminho, "config.json"), "{\"Velocidade\":2,\"Camera\":\"auto\",\"Obs\":{\"Senha\":\"\",\"Porta\":4460,"
                    + "\"Segura\":true,\"Cobre\":true,\"Cobertura\":\"Celular\",\"Junto\":true,\"Fonte\":null,\"Folga\":2},\"VersaoDispensada\":null}");
                File.WriteAllText(Path.Combine(pasta.Caminho, "presets.json"),
                    "{\"Cenas\":{\"4\":{\"Nome\":\"Mesa\",\"Obs\":\"PREGADOR\"}},\"Posicoes\":{\"usb-1111-2222\":{\"4\":{\"Pan\":30,\"Tilt\":5,\"Zoom\":200}}}}");
                var obs = new ObsDeMentira();
                using (var a = new Aplicativo(pasta, obs: obs))
                {
                    Assert.Equal("uma pessoa no palco", Encoding.UTF8.GetString(new Armazem(pasta.Caminho).LerFoto(a.Numero(4).Foto) ?? new byte[0]));
                    Assert.Equal(new object[] { 2, 4460 }, new object[] { a.Tela().Velocidade, obs.Porta });
                    Assert.Equal(new[] { "Mesa", "pronta" }, new[] { a.Numero(4).Nome, a.Numero(4).Estado });
                    a.Pedidos.Clear();
                    a.Toque(Tecla.N4);
                    Assert.Equal("Indo para Mesa…", a.Mensagem);
                    Assert.Single(a.Pedidos, p => p.Tipo == "ir"); // a câmera parte no toque, sem esperar por ninguém
                    a.Esperar(6000);
                    Assert.Equal(30, a.Pan);
                }
            }
        }

        [Fact]
        public void O_que_nao_e_foto_nossa_fica_onde_esta()
        {
            using (var pasta = new PastaTemporaria())
            {
                string fotos = Path.Combine(pasta.Caminho, "fotos"), deles = Path.Combine(fotos, "casamento.png");
                Directory.CreateDirectory(fotos);
                File.WriteAllText(deles, "guardado aqui pela pessoa");
                using (new Aplicativo(pasta)) Assert.True(File.Exists(deles));
            }
        }
    }
}
