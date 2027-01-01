using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>A mesma tecla leva a câmera e troca a cena da live, e o giro fica escondido pelo jeito que a equipe escolheu.</summary>
    public class CenaNaTeclaTestes
    {
        private const string PorCima = "Celular";

        [Theory]
        [InlineData(true, "parada")]
        [InlineData(false, "giro")]
        public void A_ligacao_com_o_obs_guardada_pela_versao_1_3_continua_valendo(bool segura, string giro)
        {
            using (var pasta = new PastaTemporaria())
            {
                System.IO.Directory.CreateDirectory(pasta.Caminho);
                System.IO.File.WriteAllText(System.IO.Path.Combine(pasta.Caminho, "config.json"),
                    "{\"Velocidade\":2,\"Camera\":\"auto\",\"Obs\":{\"Senha\":\"\",\"Porta\":4460,\"Segura\":" + (segura ? "true" : "false") + ",\"Fonte\":null,\"Folga\":2},\"Compacto\":false}");
                System.IO.File.WriteAllText(System.IO.Path.Combine(pasta.Caminho, "presets.json"), "{\"Cenas\":{\"4\":{\"Nome\":\"Mesa\"}},\"Posicoes\":{\"usb-1111-2222\":{\"4\":{\"Pan\":30,\"Tilt\":5,\"Zoom\":200}}}}");
                var obs = new ObsDeMentira();
                using (var a = new Aplicativo(pasta, obs: obs))
                {
                    Assert.Equal(new object[] { 4460, giro, 2, false }, new object[] { obs.Porta, a.Tela().Obs.Giro, a.Tela().Obs.Folga, a.Tela().Obs.Junto });
                    Assert.Equal(new[] { "Mesa", "pronta", null }, new[] { a.Numero(4).Nome, a.Numero(4).Estado, a.Numero(4).Cena });
                    a.Toque(Tecla.N4); a.Esperar(6000);
                    Assert.Equal(30, a.Pan);
                }
            }
        }

        [Theory]
        [InlineData("Celular", "Indo para Ceia, com Celular no ar…")]
        [InlineData("parada", "Indo para Ceia, com a imagem parada…")]
        public void A_tecla_leva_a_camera_e_a_live_juntas_sem_mostrar_o_giro(string com, string fala)
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(com))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.Equal(fala, c.A.Mensagem);
                Assert.Equal(com == "parada" ? "LOUVOR" : com, c.Obs.NoAr);
                Assert.False(c.Obs.NaLive);
                c.A.Esperar(7000);

                Assert.Equal("PREGADOR", c.Obs.NoAr);
                Assert.True(c.Obs.NaLive);
                Assert.Equal(0, c.AndouNoAr);
                Assert.InRange(c.QuietaAoSoltar, 400, 1100);
                Assert.Equal("Em Ceia", c.A.Mensagem);
                Assert.True(c.A.Pan > 40);
            }
        }

        [Fact]
        public void Coberto_por_outra_cena_a_tecla_sem_cena_volta_para_a_de_antes()
        {
            using (Culto c = new Culto().Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                Assert.Equal(new[] { PorCima, "LOUVOR" }, c.Obs.Passou);
                Assert.Equal(0, c.AndouNoAr);
            }
        }

        [Fact]
        public void A_camera_so_sai_quando_a_transicao_acaba()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.Obs.Transicao = 1200;
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.N4); c.A.Esperar(1000);
                Assert.DoesNotContain(c.A.Pedidos, p => p.Tipo == "ir");
                c.A.Esperar(300);
                Assert.Single(c.A.Pedidos, p => p.Tipo == "ir");
                c.A.Esperar(7000);
                Assert.Equal(0, c.AndouNoAr);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Com_o_giro_a_vista_a_cena_da_tecla_entra_na_hora()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra("giro"))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(40);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
                Assert.Equal("Indo para Ceia…", c.A.Mensagem);
                c.A.Esperar(6000);
                Assert.Equal(0, c.Obs.Seguradas);
                Assert.True(c.AndouNoAr > 500);
                Assert.Equal(new[] { "PREGADOR" }, c.Obs.Passou);
            }
        }

        [Fact]
        public void Tecla_sem_posicao_so_troca_a_cena_da_live()
        {
            using (Culto c = new Culto().Cubra(PorCima))
            {
                Assert.Equal("vazia", c.A.Numero(7).Estado);
                c.Junte(7, "Letra");
                Assert.Equal("pronta", c.A.Numero(7).Estado);
                c.A.Toque(Tecla.N1); c.A.Esperar(2000);
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.N7); c.A.Esperar(100);
                Assert.Equal("Letra", c.Obs.NoAr);
                Assert.Equal("No ar: Letra", c.A.Mensagem);
                Assert.Empty(c.A.Pedidos);
                Assert.True(c.A.Numero(1).Atual); // a câmera não saiu do lugar
            }
        }

        [Fact]
        public void Gravar_em_uma_tecla_que_so_troca_a_live_tambem_pede_para_segurar()
        {
            using (Culto c = new Culto().Junte(7, "Letra"))
            {
                c.A.Toque(Tecla.Dividir); c.A.Toque(Tecla.N7, 200); c.A.Esperar(300);
                Assert.Equal("O 7 já tem Bateria. Para trocar, segure o 7.", c.A.Mensagem);
                c.A.Toque(Tecla.N7, 900); c.A.Esperar(200);
                Assert.Equal("Gravado no 7: Bateria", c.A.Mensagem);
                Assert.Equal("Letra", c.A.Numero(7).Cena); // a cena da live continua nela
            }
        }

        /// <summary>Por VISCA a câmera guarda as cenas nela mesma, e não conta quando chega.</summary>
        private static Aplicativo PorVisca(ObsDeMentira obs)
        {
            var a = new Aplicativo(muda: r => r.PresetsNaCamera = true, chave: "visca", obs: obs);
            a.Tela("obsLigar", x => x.V = "segredo"); a.Esperar(100);
            a.Tela("editar");
            a.Toque(Tecla.N4); a.Tela("cenaObs", x => x.V = "PREGADOR");
            a.Toque(Tecla.N7); a.Tela("cenaObs", x => x.V = "Letra");
            a.Tela("editar");
            a.Grave(4); a.Esperar(3000);
            a.Toque(Tecla.Direita, 500); a.Esperar(500);
            a.Pedidos.Clear(); obs.Fotos.Clear(); obs.Passou.Clear();
            return a;
        }

        [Fact]
        public void Por_visca_a_tecla_tambem_leva_a_camera_e_a_live()
        {
            var obs = new ObsDeMentira();
            using (Aplicativo a = PorVisca(obs))
            {
                a.Toque(Tecla.N4); a.Esperar(300);
                Assert.True(obs.Parada);
                Assert.Single(a.Pedidos, p => p.Tipo == "memoria" && p.N == 4 && !p.Liga);
                a.Esperar(7000);
                Assert.Equal("PREGADOR", obs.NoAr);
                a.Toque(Tecla.N7); a.Esperar(100); // nunca foi gravada por aqui: só troca a live
                Assert.Equal("Letra", obs.NoAr);
                Assert.Single(a.Pedidos);
            }
        }

        [Fact]
        public void Por_visca_a_foto_espera_o_tempo_da_viagem()
        {
            var obs = new ObsDeMentira();
            using (Aplicativo a = PorVisca(obs))
            {
                new Armazem(a.Pasta.Caminho).ApagarFoto("visca-4");
                a.Abrir();
                a.Tela("obsGiro", x => x.V = "giro");
                long partiu = a.Agora;
                a.Toque(Tecla.N4); a.Esperar(8000);
                Assert.Equal("visca-4", obs.Fotos.Single().Nome);
                Assert.True(obs.Fotos.Single().Hora - partiu > 3000, $"fotografou {obs.Fotos.Single().Hora - partiu} ms depois de partir");
            }
        }

        [Fact]
        public void Sem_a_camera_a_tecla_ainda_troca_a_cena_da_live()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR"))
            {
                c.A.Tomadas.Aparelhos[0].Ligado = false; c.A.Esperar(1500);
                Assert.False(c.A.Tela().Camera.Conectada);
                c.A.Toque(Tecla.N4); c.A.Esperar(100);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
                c.A.Toque(Tecla.N1); c.A.Esperar(100);
                Assert.Equal(c.A.Tela().Camera.Problema, c.A.Mensagem);
            }
        }

        [Fact]
        public void Sem_o_obs_a_tecla_so_leva_a_camera()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Junte(7, "Letra").Cubra(PorCima))
            {
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                c.A.Toque(Tecla.N4); c.A.Esperar(40);
                Assert.Equal("Indo para Ceia…", c.A.Mensagem);
                c.A.Esperar(6000);
                Assert.True(c.A.Pan > 40);
                Assert.Equal("vazia", c.A.Numero(7).Estado);
                c.A.Toque(Tecla.N7);
                Assert.Equal("Bateria troca a cena do OBS, e ele não está ligado.", c.A.Mensagem);
                Assert.Empty(c.Obs.Passou);
            }
        }

        [Fact]
        public void Cena_que_sumiu_do_obs_nao_atrapalha_a_camera_e_a_tela_conta()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR"))
            {
                Assert.False(c.A.Numero(4).Sumiu);
                c.Obs.Cenas = c.Obs.Cenas.Where(x => x.Nome != "PREGADOR").ToArray(); // mudaram o nome dela no OBS
                c.Obs.Contar();
                Assert.Equal(new object[] { "PREGADOR", true }, new object[] { c.A.Numero(4).Cena, c.A.Numero(4).Sumiu });
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                Assert.Equal("LOUVOR", c.Obs.NoAr);
                Assert.Equal("Em Ceia. A cena PREGADOR não existe mais no OBS.", c.A.Mensagem);
                Assert.Equal(0, c.AndouNoAr);
            }
        }

        [Fact]
        public void A_cena_da_live_fica_guardada_na_tecla_ate_a_pessoa_tirar()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR"))
            {
                c.A.Abrir();
                Assert.Equal(new[] { "Ceia", "PREGADOR" }, new[] { c.A.Numero(4).Nome, c.A.Numero(4).Cena });
                c.Junte(4, "Não existe");
                Assert.Equal("PREGADOR", c.A.Numero(4).Cena);
                c.Junte(4, "");
                Assert.Null(c.A.Numero(4).Cena);
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                Assert.Equal("LOUVOR", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Tecla_livre_que_ganha_uma_cena_da_live_ganha_o_nome_dela()
        {
            using (var c = new Culto())
            {
                c.Obs.Cenas = c.Obs.Cenas.Concat(new[] { ObsDeMentira.Cena("Abertura com contagem", "Vídeo") }).ToArray();
                c.Obs.Contar();
                c.Junte(9, "Abertura com contagem");
                Assert.Equal("Abertura com c", c.A.Numero(9).Nome); // o tamanho que cabe na tecla
                c.Junte(8, "Letra");
                Assert.Equal("Teclado", c.A.Numero(8).Nome);
            }
        }

        [Theory]
        [InlineData("Celular")]
        [InlineData("parada")]
        public void Trocar_de_ideia_no_caminho_termina_na_cena_da_ultima_tecla(string com)
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Junte(1, "LOUVOR").Cubra(com))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(700);
                c.A.Toque(Tecla.N1); c.A.Esperar(7000);
                Assert.Equal("LOUVOR", c.Obs.NoAr);
                Assert.True(c.Obs.NaLive);
                Assert.Equal(0, c.AndouNoAr);
                Assert.Equal(0, c.A.Pan);
            }
        }

        [Theory]
        [InlineData("Letra", "Letra")]       // não mostra a câmera: entra já
        [InlineData("PREGADOR", "Celular")]  // mostra: espera a câmera chegar na Ceia
        public void Cena_pedida_no_meio_do_caminho_nao_mostra_o_giro(string cena, string logoDepois)
        {
            using (Culto c = new Culto().Junte(7, cena).Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                c.A.Toque(Tecla.N7); c.A.Esperar(100);
                Assert.Equal(logoDepois, c.Obs.NoAr);
                c.A.Esperar(7000);
                Assert.Equal(cena, c.Obs.NoAr);
                Assert.Equal(0, c.AndouNoAr);
                Assert.True(c.A.Pan > 40);
                Assert.True(c.A.Numero(4).Atual);
            }
        }

        [Fact]
        public void Quem_pega_a_camera_na_mao_ja_ve_a_cena_da_tecla()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                c.A.Desce(Tecla.Esquerda); c.A.Esperar(40);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Voltar_desfaz_a_troca_da_camera_e_a_da_live()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                c.A.Toque(Tecla.Virgula); c.A.Esperar(7000);
                Assert.Equal("LOUVOR", c.Obs.NoAr);
                Assert.Equal(0, c.A.Pan);
                c.A.Toque(Tecla.Virgula); c.A.Esperar(7000);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
                Assert.True(c.A.Pan > 40);
                Assert.Equal(0, c.AndouNoAr);
            }
        }

        [Fact]
        public void Voltar_depois_de_uma_tecla_que_so_troca_a_live_nao_mexe_na_camera()
        {
            using (Culto c = new Culto().Junte(7, "Letra"))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                c.A.Toque(Tecla.N7); c.A.Esperar(200);
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.Virgula); c.A.Esperar(200);
                Assert.Equal("LOUVOR", c.Obs.NoAr);
                Assert.Empty(c.A.Pedidos);
                Assert.True(c.A.Numero(4).Atual);
                c.A.Toque(Tecla.Virgula); c.A.Esperar(200);
                Assert.Equal("Letra", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Voltar_do_centro_nao_mexe_na_live()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                c.A.Toque(Tecla.Enter, 900); c.A.Esperar(7000);
                Assert.Equal(0, c.A.Pan);
                c.A.Toque(Tecla.Virgula); c.A.Esperar(7000);
                Assert.True(c.A.Pan > 40);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Voltar_nao_troca_a_live_quando_a_tecla_nao_trocou()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Junte(1, "PREGADOR").Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                c.A.Toque(Tecla.N1); c.A.Esperar(7000);
                c.A.Toque(Tecla.Virgula); c.A.Esperar(7000);
                Assert.True(c.A.Pan > 40);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Apertar_de_novo_logo_na_chegada_nao_adianta_a_live()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4);
                for (int i = 0; i < 700 && c.A.Mensagem != "Em Ceia"; i++) c.A.Esperar(10);
                c.A.Toque(Tecla.N4); c.A.Esperar(3000);
                Assert.InRange(c.QuietaAoSoltar, 400, 1500); // o OBS recebe a imagem com um atraso, e a folga existe por causa dele
                Assert.Equal("PREGADOR", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Apertar_de_novo_a_tecla_em_que_a_camera_ja_esta_nao_cobre_a_live()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                c.Obs.Passou.Clear();
                c.A.Toque(Tecla.N4); c.A.Esperar(3000);
                Assert.Empty(c.Obs.Passou);
                Assert.Equal("Em Ceia", c.A.Mensagem);
                c.Obs.Trocar("Letra");
                c.A.Toque(Tecla.N4); c.A.Esperar(100);
                Assert.Equal(new[] { "Letra", "PREGADOR" }, c.Obs.Passou); // direto, sem passar pela cobertura
            }
        }

        [Fact]
        public void Se_o_obs_nao_esconde_a_cena_da_tecla_entra_assim_mesmo()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Cubra(PorCima))
            {
                c.Obs.Aceita = false;
                c.A.Toque(Tecla.N4); c.A.Esperar(60);
                Assert.Equal("PREGADOR", c.Obs.NoAr);
                Assert.Equal("Indo para Ceia… (o OBS não trocou de cena)", c.A.Mensagem);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Voltar_nao_mexe_na_cena_que_a_pessoa_escolheu_no_obs(bool depoisDaTecla)
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR"))
            {
                if (depoisDaTecla) { c.A.Toque(Tecla.N4); c.A.Esperar(7000); }
                c.Obs.Trocar("Letra");
                c.A.Toque(Tecla.Virgula); c.A.Esperar(7000);
                Assert.Equal("Letra", c.Obs.NoAr);
            }
        }

        [Fact]
        public void Com_a_camera_fora_do_ar_ela_gira_sem_mexer_na_live()
        {
            using (Culto c = new Culto().Cubra(PorCima))
            {
                c.Obs.Trocar("Letra");
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.Equal("Indo para Ceia…", c.A.Mensagem);
                c.A.Esperar(7000);
                Assert.Equal(new[] { "Letra" }, c.Obs.Passou);
                Assert.True(c.A.Pan > 40);
            }
        }

        [Fact]
        public void O_que_cobre_o_giro_e_escolhido_na_tela_e_fica_guardado()
        {
            using (var c = new Culto())
            {
                ObsPainel Obs() => c.A.Tela().Obs;
                Assert.Equal("parada", Obs().Giro);
                Assert.Equal(new[] { "LOUVOR", "PREGADOR", "Celular", "Letra" }, Obs().Cenas);
                Assert.Equal(new[] { "Celular", "Letra" }, Obs().Cobrem); // as outras mostram a mesma câmera

                c.A.Tela("obsGiro", x => x.V = "cena");
                Assert.Equal("cena", Obs().Giro);
                Assert.Null(Obs().Cobertura);
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.True(c.Obs.Parada); // enquanto ninguém escolhe qual, a imagem parada esconde
                c.A.Esperar(7000);

                c.A.Tela("obsCobertura", x => x.V = "LOUVOR");
                Assert.Null(Obs().Cobertura);
                c.A.Tela("obsCobertura", x => x.V = "Celular");
                c.A.Esperar(200);
                c.A.Abrir();
                Assert.Equal(new[] { "cena", "Celular" }, new[] { Obs().Giro, Obs().Cobertura });
                foreach (string giro in new[] { "giro", "parada", "qualquer", "cena" })
                {
                    c.A.Tela("obsGiro", x => x.V = giro);
                    Assert.Equal(giro == "qualquer" ? "parada" : giro, Obs().Giro);
                }
                Assert.Equal("Celular", Obs().Cobertura);
            }
        }

        [Fact]
        public void Cobertura_que_passou_a_mostrar_a_camera_vira_imagem_parada()
        {
            using (Culto c = new Culto().Cubra(PorCima))
            {
                c.Obs.Cenas = c.Obs.Cenas.Select(x => x.Nome == PorCima ? ObsDeMentira.Cena(PorCima, "Iriun", "PTZ") : x).ToArray();
                c.Obs.Contar();
                Assert.Null(c.A.Tela().Obs.Cobertura);
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.Equal("Indo para Ceia, com a imagem parada…", c.A.Mensagem);
                Assert.True(c.Obs.Parada);
            }
        }

        [Fact]
        public void Experimentar_poe_a_outra_cena_no_ar_por_dois_segundos()
        {
            using (Culto c = new Culto().Cubra(PorCima))
            {
                c.A.Pedidos.Clear();
                c.A.Tela("obsTestar"); c.A.Esperar(200);
                Assert.Equal("Celular no ar por 2 segundos. Olhe no OBS.", c.A.Mensagem);
                Assert.Equal(PorCima, c.Obs.NoAr);
                c.A.Esperar(3000);
                Assert.Equal("LOUVOR", c.Obs.NoAr);
                Assert.Equal("A live voltou para a câmera", c.A.Mensagem);
                Assert.InRange(c.FicouEscondida, 1800, 2300);
                Assert.Empty(c.A.Pedidos);
            }
        }

        [Fact]
        public void Experimentar_com_a_camera_fora_do_ar_explica()
        {
            using (var c = new Culto())
            {
                c.Obs.Trocar("Letra");
                c.A.Tela("obsTestar"); c.A.Esperar(3000);
                Assert.Equal("A câmera está fora do ar. Ponha ela no ar e experimente de novo.", c.A.Mensagem);
                Assert.Equal(new[] { "Letra" }, c.Obs.Passou);
            }
        }

        /// <summary>Leva nove segundos até qualquer cena.</summary>
        private sealed class Vagarosa : Gravadora
        {
            private readonly Dictionary<Eixo, (int de, int para, long desde)> _viagens = new Dictionary<Eixo, (int, int, long)>();
            public bool Lenta;
            public Vagarosa(ICamera dentro, Func<long> agora) : base(dentro, agora) { }

            public override void Apontar(Eixo eixo, int valor)
            {
                if (!Lenta) base.Apontar(eixo, valor);
                else if (!_viagens.TryGetValue(eixo, out var v) || v.para != valor) _viagens[eixo] = (Dentro.Ler(eixo).Value, valor, Agora());
            }

            public override int? Ler(Eixo eixo)
            {
                if (_viagens.TryGetValue(eixo, out var v)) Dentro.Apontar(eixo, v.de + (int)((v.para - v.de) * Math.Min(1, (Agora() - v.desde) / 9000.0)));
                return Dentro.Ler(eixo);
            }
        }

        [Theory]
        [InlineData("Celular", 9000, 11000)]
        [InlineData("parada", 5900, 6100)]
        public void Com_outra_cena_no_ar_da_para_esperar_uma_camera_lenta(string com, int minimo, int maximo)
        {
            Vagarosa lenta = null;
            using (Culto c = new Culto((real, agora) => lenta = new Vagarosa(real, agora)).Cubra(com))
            {
                lenta.Lenta = true;
                c.A.Toque(Tecla.N4); c.A.Esperar(14000);
                Assert.InRange(c.FicouEscondida, minimo, maximo);
                if (com == PorCima) Assert.Equal(0, c.AndouNoAr);
                Assert.True(c.Obs.NaLive);
            }
        }

        [Fact]
        public void A_tela_sabe_qual_cena_esta_na_live()
        {
            using (Culto c = new Culto().Junte(4, "PREGADOR").Junte(7, "Letra"))
            {
                bool[] NoAr() => c.A.Tela().Teclas.Select(t => t.NoAr).ToArray();
                Assert.DoesNotContain(true, NoAr());
                c.Obs.Trocar("Letra");
                Assert.Equal(new[] { 7 }, Enumerable.Range(0, 10).Where(n => NoAr()[n]));
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                Assert.Equal(new[] { 4 }, Enumerable.Range(0, 10).Where(n => NoAr()[n]));
                c.Junte(1, "PREGADOR"); // a mesma cena da live, com a câmera em outro lugar
                Assert.Equal(new[] { 4 }, Enumerable.Range(0, 10).Where(n => NoAr()[n]));
                c.A.Toque(Tecla.Esquerda); c.A.Esperar(500);
                Assert.DoesNotContain(true, NoAr());
            }
        }
    }
}
