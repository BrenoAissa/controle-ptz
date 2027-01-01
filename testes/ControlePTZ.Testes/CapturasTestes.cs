using System;
using System.IO;
using System.Linq;
using System.Text;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>A live no ar, com o OBS ligado e as cenas 1 e 4 gravadas, uma longe da outra. A câmera começa parada na 4.</summary>
    internal sealed class Culto : IDisposable
    {
        public readonly ObsDeMentira Obs = new ObsDeMentira();
        public readonly Aplicativo A;

        public Culto(bool ligar = true, Action<Recursos> muda = null)
        {
            A = new Aplicativo(muda: muda, obs: Obs);
            if (ligar) A.Tela("obsLigar", x => { x.V = "segredo"; x.N = 4455; });
            A.Esperar(100);
            A.Grave(1); A.Esperar(2000);
            A.Tela("velocidade", x => x.N = 2);
            A.Toque(Tecla.Direita, 1500); A.Toque(Tecla.Mais, 600); A.Esperar(1500);
            A.Grave(4); A.Esperar(2000);
            Obs.Pedidas.Clear();
        }

        /// <summary>O que a captura da tecla mostra. Nulo: a tecla está sem captura.</summary>
        public string Vista(int n)
        {
            byte[] foto = new Armazem(A.Pasta.Caminho).LerFoto(A.Numero(n).Foto);
            return foto == null ? null : Encoding.UTF8.GetString(foto);
        }

        public string[] NoDisco()
        {
            string pasta = A.Pasta.De("fotos");
            return Directory.Exists(pasta) ? Directory.GetFiles(pasta).Select(Path.GetFileName).OrderBy(n => n).ToArray() : new string[0];
        }

        public void Dispose() => A.Dispose();
    }

    /// <summary>Cada número mostra uma captura do que está gravado nele. Ela só muda quando a pessoa grava.</summary>
    public class CapturasTestes
    {
        [Fact]
        public void Gravar_tira_a_captura_na_hora_e_outra_com_a_camera_assentada()
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.Esquerda, 500); c.A.Esperar(1500);
                Assert.Null(c.A.Numero(2).Foto);
                c.A.Grave(2);
                string naHora = c.A.Numero(2).Foto;
                Assert.NotNull(naHora);
                Assert.Equal(c.A.Onde, c.Vista(2));
                c.A.Esperar(1500);
                Assert.Equal(c.A.Onde, c.Vista(2));
                Assert.NotEqual(naHora, c.A.Numero(2).Foto); // a tela percebe que é outra
                Assert.Equal(new[] { "PTZ", "PTZ" }, c.Obs.Pedidas);
                Assert.Equal(new[] { "usb-1111-2222-1.jpg", "usb-1111-2222-2.jpg", "usb-1111-2222-4.jpg" }, c.NoDisco());
            }
        }

        [Fact]
        public void Usar_as_cenas_nao_muda_captura_nenhuma_nem_em_outro_dia()
        {
            using (var c = new Culto())
            {
                string[] Vistas() => new[] { c.Vista(1), c.Vista(4) };
                void Usar()
                {
                    foreach (Tecla t in new[] { Tecla.N1, Tecla.N4, Tecla.N1, Tecla.Virgula, Tecla.Enter }) { c.A.Toque(t); c.A.Esperar(7000); }
                    c.A.Toque(Tecla.Cima, 400); c.A.Esperar(3000);
                }
                string[] antes = Vistas();
                Assert.Equal(2, antes.Distinct().Count(v => v != null));
                Usar();
                foreach (string foto in Directory.GetFiles(c.A.Pasta.De("fotos"))) File.SetLastWriteTime(foto, DateTime.Now.AddDays(-7));
                c.A.Abrir();
                Usar();
                Assert.Empty(c.Obs.Pedidas);
                Assert.Equal(antes, Vistas());
            }
        }

        [Fact]
        public void Gravar_por_cima_troca_a_captura()
        {
            using (var c = new Culto())
            {
                string antes = c.Vista(1);
                c.A.Grave(1); c.A.Esperar(2000);
                Assert.Equal(c.A.Onde, c.Vista(1));
                Assert.NotEqual(antes, c.Vista(1));
                Assert.Equal(new[] { "usb-1111-2222-1.jpg", "usb-1111-2222-4.jpg" }, c.NoDisco()); // no lugar da antiga, sem acumular
            }
        }

        [Theory]
        [InlineData("seta")]
        [InlineData("roda")]
        [InlineData("outra cena")]
        public void Quem_sai_logo_depois_de_gravar_fica_com_a_captura_da_hora(string como)
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.Dividir); c.A.Toque(Tecla.N2);
                string gravado = c.A.Onde;
                if (como == "seta") c.A.Toque(Tecla.Esquerda, 800);
                if (como == "roda") c.A.Tela("scroll", x => x.N = -3);
                if (como == "outra cena") c.A.Toque(Tecla.N1);
                c.A.Esperar(6000);
                Assert.NotEqual(gravado, c.A.Onde);
                Assert.Equal(gravado, c.Vista(2));
                Assert.Single(c.Obs.Pedidas);
            }
        }

        [Fact]
        public void Duas_teclas_gravadas_em_seguida_ganham_cada_uma_a_sua()
        {
            using (var c = new Culto())
            {
                c.Obs.Demora = 250; // a captura da primeira ainda está a caminho quando a segunda é gravada
                c.A.Toque(Tecla.Dividir); c.A.Toque(Tecla.N2);
                c.A.Toque(Tecla.Dividir); c.A.Toque(Tecla.N3);
                c.A.Esperar(3000);
                Assert.Equal(new[] { c.A.Onde, c.A.Onde }, new[] { c.Vista(2), c.Vista(3) });
            }
        }

        [Fact]
        public void Captura_que_demora_e_ja_mostra_outro_lugar_nao_serve()
        {
            using (var c = new Culto())
            {
                c.Obs.Demora = 900; // um OBS engasgado só tira a imagem quando a câmera já saiu dali
                c.A.Toque(Tecla.Dividir); c.A.Toque(Tecla.N2);
                c.A.Toque(Tecla.Esquerda, 1500); c.A.Esperar(4000);
                Assert.Null(c.A.Numero(2).Foto);
                c.A.Grave(3); c.A.Esperar(4000); // parada no lugar, a demora não atrapalha
                Assert.Equal(c.A.Onde, c.Vista(3));
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3000)]
        public void Desfazer_a_gravacao_devolve_a_captura_de_antes(int espera)
        {
            using (var c = new Culto())
            {
                string antes = c.Vista(1);
                c.A.Grave(1); c.A.Esperar(espera);
                Assert.NotEqual(antes, c.Vista(1));
                c.A.Tela("desfazer");
                Assert.Equal(antes, c.Vista(1));
                c.A.Esperar(3000);
                Assert.Equal(antes, c.Vista(1));
            }
        }

        [Fact]
        public void Voltar_para_a_cena_logo_depois_de_desfazer_nao_tira_outra_captura()
        {
            using (var c = new Culto())
            {
                c.A.Grave(4);
                c.A.Tela("desfazer");
                string devolvida = c.A.Numero(4).Foto;
                Assert.NotNull(devolvida);
                c.A.Toque(Tecla.N4); c.A.Esperar(3000);
                Assert.Equal("Em Ceia", c.A.Mensagem);
                Assert.Equal(devolvida, c.A.Numero(4).Foto);
            }
        }

        [Fact]
        public void Captura_a_caminho_nao_entra_depois_de_desfazer()
        {
            using (var c = new Culto())
            {
                string antes = c.Vista(1);
                c.Obs.Demora = 250;
                c.A.Toque(Tecla.Dividir); c.A.Toque(Tecla.N1);
                c.A.Tela("desfazer");
                c.A.Esperar(3000);
                Assert.Equal(antes, c.Vista(1));
            }
        }

        [Fact]
        public void Desfazer_a_primeira_gravacao_de_uma_tecla_deixa_ela_sem_captura()
        {
            using (var c = new Culto())
            {
                c.A.Grave(2);
                Assert.NotNull(c.A.Numero(2).Foto);
                c.A.Tela("desfazer"); c.A.Esperar(3000);
                Assert.Null(c.A.Numero(2).Foto);
                Assert.Equal(new[] { "usb-1111-2222-1.jpg", "usb-1111-2222-4.jpg" }, c.NoDisco());
            }
        }

        [Fact]
        public void Liberar_a_tecla_apaga_a_captura_e_desfazer_devolve()
        {
            using (var c = new Culto())
            {
                string antes = c.Vista(1);
                c.A.Tela("editar"); c.A.Toque(Tecla.N1); c.A.Tela("apagar");
                Assert.Null(c.A.Numero(1).Foto);
                Assert.Equal(new[] { "usb-1111-2222-4.jpg" }, c.NoDisco());
                c.A.Tela("desfazer");
                Assert.NotNull(antes);
                Assert.Equal(antes, c.Vista(1));
            }
        }

        [Fact]
        public void Gravar_por_cima_com_o_obs_fechado_tira_a_captura_que_mostra_outro_lugar()
        {
            using (var c = new Culto())
            {
                string outra = c.Vista(4);
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                c.A.Grave(1); c.A.Esperar(3000);
                Assert.Null(c.A.Numero(1).Foto);
                Assert.Empty(c.Obs.Pedidas);
                Assert.NotNull(outra);
                Assert.Equal(outra, c.Vista(4));
            }
        }

        [Fact]
        public void Sem_ligar_o_obs_gravar_funciona_e_as_teclas_ficam_como_sempre()
        {
            using (var c = new Culto(ligar: false))
            {
                Assert.True(c.Obs.Desligado);
                Assert.Equal(new[] { "pronta", "pronta" }, new[] { c.A.Numero(1).Estado, c.A.Numero(4).Estado });
                Assert.All(c.A.Tela().Teclas, t => Assert.Null(t.Foto));
                Assert.Empty(c.NoDisco());
            }
        }

        [Fact]
        public void Por_visca_a_cena_gravada_na_memoria_da_camera_tambem_ganha_captura()
        {
            using (var c = new Culto(muda: r => r.PresetsNaCamera = true))
            {
                c.A.Toque(Tecla.Esquerda, 500); c.A.Esperar(1500);
                c.A.Grave(3); c.A.Esperar(2000);
                Assert.Equal(c.A.Onde, c.Vista(3));
            }
        }

        [Fact]
        public void As_capturas_continuam_na_proxima_abertura_e_sao_de_cada_camera()
        {
            using (var c = new Culto())
            {
                string antes = c.Vista(1);
                Assert.NotNull(antes);
                c.A.Abrir();
                Assert.Equal(antes, c.Vista(1));
                EstadoCamera outra = c.A.Tela().Camera;
                outra.Chave = "usb-9999-8888";
                c.A.Central.Receber(new Evento { Tipo = "estado", Estado = outra });
                Assert.Null(c.A.Numero(1).Foto);
            }
        }

        [Fact]
        public void Tecla_sem_posicao_gravada_nao_mostra_captura()
        {
            using (var c = new Culto())
            {
                Assert.NotNull(c.A.Numero(1).Foto);
                File.Delete(c.A.Pasta.De("presets.json"));
                Directory.Delete(c.A.Pasta.De("copias"), true);
                c.A.Abrir();
                Assert.Equal("vazia", c.A.Numero(1).Estado);
                Assert.Null(c.A.Numero(1).Foto);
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
