using System;
using System.IO;
using System.Linq;
using System.Text;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>Cada tecla mostra a foto do que ela enquadra, tirada do OBS. As fotos ficam só no computador.</summary>
    public class FotosTestes
    {
        private static string[] NoDisco(Culto c)
        {
            string pasta = Path.Combine(c.A.Pasta.Caminho, "fotos");
            return Directory.Exists(pasta) ? Directory.GetFiles(pasta).Select(Path.GetFileName).OrderBy(n => n).ToArray() : new string[0];
        }

        private static void Envelhecer(Culto c)
        {
            foreach (string foto in Directory.GetFiles(Path.Combine(c.A.Pasta.Caminho, "fotos"))) File.SetLastWriteTime(foto, DateTime.Now.AddDays(-7));
        }

        private static string Lida(Culto c, int n)
        {
            byte[] foto = new Armazem(c.A.Pasta.Caminho).LerFoto(c.A.Numero(n).Foto);
            return foto == null ? null : Encoding.UTF8.GetString(foto);
        }

        [Fact]
        public void Gravar_fotografa_a_cena_depois_que_a_imagem_assenta()
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.Cima, 300); c.A.Esperar(600);
                long apertou = c.A.Agora;
                c.A.Grave(2);
                Assert.Null(c.A.Numero(2).Foto);
                c.A.Esperar(2000);
                Assert.Equal("usb-1111-2222-2", c.Obs.Fotos.Single().Nome);
                Assert.InRange(c.Obs.Fotos.Single().Hora - apertou, 1200, 1500);
                Assert.Equal("PTZ 1", Lida(c, 2));
                Assert.Equal(new[] { "usb-1111-2222-1.jpg", "usb-1111-2222-2.jpg", "usb-1111-2222-4.jpg" }, NoDisco(c));
            }
        }

        [Theory]
        [InlineData("parada")]
        [InlineData("Celular")]
        [InlineData("giro")]
        public void Chegar_em_uma_cena_sem_foto_fotografa_com_a_imagem_ao_vivo(string com)
        {
            using (Culto c = new Culto().Cubra(com))
            {
                new Armazem(c.A.Pasta.Caminho).ApagarFoto("usb-1111-2222-4");
                c.A.Abrir();
                Assert.Null(c.A.Numero(4).Foto);
                c.A.Toque(Tecla.N4); c.A.Esperar(9000);
                Assert.Equal(new[] { "usb-1111-2222-4" }, c.Obs.Fotos.Select(f => f.Nome));
                Assert.True(c.Obs.Fotos[0].NaLive);
                Assert.NotNull(c.A.Numero(4).Foto);
            }
        }

        [Fact]
        public void A_foto_do_dia_basta_e_a_de_outro_dia_e_trocada()
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(9000);
                Assert.Empty(c.Obs.Fotos);
                string antes = c.A.Numero(1).Foto;
                Envelhecer(c);
                c.A.Abrir();
                c.A.Toque(Tecla.N1); c.A.Esperar(9000);
                c.A.Toque(Tecla.N4); c.A.Esperar(9000);
                c.A.Toque(Tecla.N1); c.A.Esperar(9000);
                Assert.Equal(new[] { "usb-1111-2222-1", "usb-1111-2222-4" }, c.Obs.Fotos.Select(f => f.Nome));
                Assert.NotEqual(antes, c.A.Numero(1).Foto); // a tela percebe que é outra
            }
        }

        [Fact]
        public void Quem_mexe_na_camera_antes_nao_ganha_a_foto_errada()
        {
            using (var c = new Culto())
            {
                c.A.Grave(2); c.A.Toque(Tecla.Direita, 300); c.A.Esperar(3000);
                c.A.Grave(3); c.A.Tela("scroll", x => x.N = 2); c.A.Esperar(3000);
                c.A.Grave(5); c.A.Toque(Tecla.N1); c.A.Esperar(7000);
                Assert.Empty(c.Obs.Fotos);
                Assert.Equal(new string[] { null, null, null }, new[] { c.A.Numero(2).Foto, c.A.Numero(3).Foto, c.A.Numero(5).Foto });
            }
        }

        [Fact]
        public void Posicao_nova_pede_foto_nova_e_desfazer_ou_liberar_apaga()
        {
            using (var c = new Culto())
            {
                string antiga = c.A.Numero(4).Foto;
                Assert.NotNull(antiga);
                c.A.Grave(4);
                Assert.Null(c.A.Numero(4).Foto); // a de antes mostraria outro lugar
                c.A.Esperar(2000);
                Assert.NotEqual(antiga, c.A.Numero(4).Foto);
                c.A.Tela("desfazer");
                Assert.Null(c.A.Numero(4).Foto);

                c.A.Tela("editar"); c.A.Toque(Tecla.N1); c.A.Tela("apagar"); c.A.Tela("editar");
                Assert.Null(c.A.Numero(1).Foto);
                Assert.Empty(NoDisco(c));
            }
        }

        [Fact]
        public void As_fotos_continuam_na_proxima_abertura_e_sao_de_cada_camera()
        {
            using (var c = new Culto())
            {
                string antes = Lida(c, 1);
                Assert.NotNull(antes);
                c.A.Abrir();
                Assert.Equal(antes, Lida(c, 1));
                EstadoCamera outra = c.A.Tela().Camera;
                outra.Chave = "usb-9999-8888";
                c.A.Central.Receber(new Evento { Tipo = "estado", Estado = outra });
                Assert.Null(c.A.Numero(1).Foto);
            }
        }

        [Fact]
        public void Sem_o_obs_ninguem_pede_foto()
        {
            using (var c = new Culto(ligar: false))
            {
                c.A.Grave(2); c.A.Esperar(3000);
                Assert.Empty(c.Obs.Fotos);
                Assert.All(c.A.Tela().Teclas, t => Assert.Null(t.Foto));
            }
        }

        [Theory]
        [InlineData("..\\config")]
        [InlineData("nao-existe?1")]
        [InlineData("")]
        [InlineData(null)]
        public void Nome_estranho_de_foto_nao_le_nada(string nome)
        {
            using (var c = new Culto()) Assert.Null(new Armazem(c.A.Pasta.Caminho).LerFoto(nome));
        }
    }
}
