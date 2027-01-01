using System.Linq;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>O toque errado que estragaria a live, e o que a tela responde na hora.</summary>
    public class SegurancaTestes
    {
        /// <summary>A cena 1 no começo e a cena 4 longe dela, com a câmera parada na 4.</summary>
        private static Aplicativo ComDuasCenas()
        {
            var a = new Aplicativo();
            a.Grave(1);
            a.Toque(Tecla.Direita, 1500); a.Esperar(1000);
            a.Grave(4);
            return a;
        }

        private static int Mire(Aplicativo a, Tecla para, long ms)
        {
            a.Toque(para, ms); a.Esperar(1000);
            return a.Pan;
        }

        // ---------- gravar por cima ----------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Um_toque_grava_por_cima_de_uma_cena_pronta(bool naTela)
        {
            using (Aplicativo a = ComDuasCenas())
            {
                int cena = a.Pan, agora = Mire(a, Tecla.Esquerda, 700);
                Assert.NotEqual(cena, agora);
                a.Toque(Tecla.Dividir);
                if (!naTela) a.Toque(Tecla.N4);
                else foreach (bool desce in new[] { true, false }) { a.Tela("tecla", x => { x.K = "N4"; x.D = desce; }); a.Esperar(80); }
                a.Esperar(200);
                Assert.Equal("Gravado no 4: Ceia", a.Mensagem);
                Assert.False(a.Tela().Gravando);

                a.Toque(Tecla.N1); a.Esperar(5000);
                a.Toque(Tecla.N4); a.Esperar(5000);
                Assert.Equal(agora, a.Pan);
            }
        }

        // ---------- Enter ----------

        [Fact]
        public void Um_toque_no_Enter_leva_ao_centro()
        {
            using (var a = new Aplicativo())
            {
                Assert.NotEqual(0, Mire(a, Tecla.Direita, 900));
                a.Pedidos.Clear();
                a.Toque(Tecla.Enter);
                Assert.Equal("Indo para o centro…", a.Mensagem);
                a.Esperar(5000);
                Assert.Equal(0, a.Pan);
                Assert.Equal("No centro", a.Mensagem);
                Assert.Single(a.Pedidos, p => p.Tipo == "centro");
            }
        }

        [Fact]
        public void No_menu_da_camera_o_Enter_confirma_no_primeiro_toque()
        {
            using (var a = new Aplicativo(muda: r => r.Menu = true))
            {
                a.Tela("menu"); a.Esperar(200);
                Assert.True(a.Tela().Camera.MenuAberto);
                a.Pedidos.Clear();
                a.Toque(Tecla.Enter); a.Esperar(100);
                Assert.Single(a.Pedidos, p => p.Tipo == "centro");
                Assert.Equal("Confirmado no menu", a.Mensagem);
                Assert.Null(a.Tela().Destino);
            }
        }

        // ---------- desfazer ----------

        [Fact]
        public void O_desfazer_continua_a_mao_depois_de_mexer_na_camera()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                int cena = a.Pan;
                Mire(a, Tecla.Esquerda, 700);
                a.Grave(4);
                Mire(a, Tecla.Esquerda, 300);
                Assert.Equal("Movendo na mão", a.Mensagem);
                Assert.Equal(4, a.Tela().Desfazer);

                a.Tela("desfazer");
                Assert.Equal("Gravação desfeita", a.Mensagem);
                Assert.Null(a.Tela().Desfazer);
                a.Toque(Tecla.N4); a.Esperar(5000);
                Assert.Equal(cena, a.Pan);
            }
        }

        [Fact]
        public void O_desfazer_some_depois_de_dois_minutos()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                a.Esperar(110000);
                Assert.Equal(4, a.Tela().Desfazer);
                a.Esperar(15000);
                Assert.Null(a.Tela().Desfazer);
                a.Tela("desfazer"); // um clique atrasado não faz nada
                Assert.Equal("pronta", a.Numero(4).Estado);
            }
        }

        [Fact]
        public void Mudar_o_nome_ou_trocar_de_camera_aposenta_o_desfazer()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                a.Tela("editar"); a.Toque(Tecla.N4); a.Tela("nome", x => x.V = "Santa Ceia"); a.Tela("editar");
                Assert.Null(a.Tela().Desfazer);

                a.Grave(4);
                Assert.Equal(4, a.Tela().Desfazer);
                a.Tomadas.Ligar("Outra", "usb-3333-4444", () => new CameraSimulada(() => a.Agora));
                a.Tela("camera", x => x.V = "usb:usb-3333-4444"); a.Esperar(1500);
                Assert.Equal("usb-3333-4444", a.Tela().Camera.Chave);
                Assert.Null(a.Tela().Desfazer);
            }
        }

        // ---------- a tecla do destino ----------

        [Theory]
        [InlineData(Tecla.N1, "N1")]
        [InlineData(Tecla.Virgula, "Virgula")]
        [InlineData(Tecla.Enter, "Enter")]
        public void A_tecla_do_destino_acende_na_hora_e_apaga_quando_a_camera_chega(Tecla tecla, string nome)
        {
            using (Aplicativo a = ComDuasCenas())
            {
                a.Toque(Tecla.N1); a.Esperar(5000); a.Toque(Tecla.N4); a.Esperar(5000);
                Assert.Null(a.Tela().Destino);
                a.Toque(tecla);
                Assert.Equal(nome, a.Tela().Destino);
                Assert.True(a.Pan > 10, "ainda no caminho");
                a.Esperar(6000);
                Assert.Null(a.Tela().Destino);
            }
        }

        [Theory]
        [InlineData("seta")]
        [InlineData("roda")]
        [InlineData("cabo")]
        [InlineData("teste")]
        public void O_que_interrompe_a_viagem_apaga_a_tecla_do_destino(string oQue)
        {
            using (Aplicativo a = ComDuasCenas())
            {
                a.Toque(Tecla.N1); a.Esperar(50);
                Assert.Equal("N1", a.Tela().Destino);
                if (oQue == "seta") a.Desce(Tecla.Cima);
                if (oQue == "roda") a.Tela("scroll", x => x.N = 1);
                if (oQue == "cabo") a.Tomadas.Aparelhos[0].Ligado = false;
                if (oQue == "teste") a.Tela("testar");
                a.Esperar(oQue == "cabo" ? 2000 : 50);
                Assert.Null(a.Tela().Destino);
            }
        }

        [Fact]
        public void Voltar_sem_ter_de_onde_nao_deixa_a_tecla_acesa()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                a.TrocarMotor(); a.Esperar(1000);
                a.Toque(Tecla.Virgula); a.Esperar(3000);
                Assert.Equal("Não há posição anterior.", a.Mensagem);
                Assert.Null(a.Tela().Destino);
            }
        }

        // ---------- brilho ----------

        [Fact]
        public void O_brilho_mexido_fica_a_vista_e_volta_ao_normal_com_um_toque()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                Assert.Equal(0, a.Tela().Camera.Brilho);
                for (int i = 0; i < 3; i++) a.Tela("brilho", x => x.N = 1);
                a.Esperar(200);
                a.Toque(Tecla.N1); a.Esperar(5000);
                Assert.Equal(3, a.Tela().Camera.Brilho);
                a.TrocarMotor(); a.Esperar(1000); // motor novo: o ajuste volta, e a tela sabe dele
                Assert.Equal(3, a.Tela().Camera.Brilho);

                a.Tela("brilhoNormal"); a.Esperar(200);
                Assert.Equal(0, a.Tela().Camera.Brilho);
                Assert.Equal("Brilho normal", a.Mensagem);
            }
        }

        [Fact]
        public void Camera_sem_brilho_nao_mostra_valor()
        {
            using (var a = new Aplicativo(muda: r => r.Brilho = null))
            {
                Assert.Null(a.Tela().Camera.Brilho);
                a.Pedidos.Clear();
                a.Tela("brilhoNormal");
                Assert.Empty(a.Pedidos);
            }
        }

        [Fact]
        public void As_cenas_das_versoes_com_emoji_continuam_iguais_sem_ele()
        {
            using (var pasta = new PastaTemporaria())
            {
                System.IO.Directory.CreateDirectory(pasta.Caminho);
                System.IO.File.WriteAllText(pasta.De("presets.json"),
                    "{\"Cenas\":{\"4\":{\"Emoji\":\"🍞\",\"Nome\":\"Santa Ceia\"}},\"Posicoes\":{\"usb-1111-2222\":{\"4\":{\"Pan\":30,\"Tilt\":5,\"Zoom\":100}}}}");
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal(new[] { "Santa Ceia", "pronta" }, new[] { a.Numero(4).Nome, a.Numero(4).Estado });
                    a.Toque(Tecla.N4); a.Esperar(5000);
                    Assert.Equal(30, a.Pan);
                    Assert.Equal("Em Santa Ceia", a.Mensagem);
                }
            }
        }

        // ---------- modo compacto ----------

        [Fact]
        public void O_modo_compacto_fica_guardado_e_termina_a_edicao()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                Assert.False(a.Tela().Compacto);
                a.Tela("editar");
                a.Tela("compacto");
                Assert.True(a.Tela().Compacto);
                Assert.False(a.Tela().Editando);
                a.Esperar(300); a.Abrir();
                Assert.True(a.Tela().Compacto);
                a.Tela("compacto");
                Assert.False(a.Tela().Compacto);
            }
        }

        [Fact]
        public void Com_o_teste_rodando_a_janela_nao_encolhe()
        {
            using (Aplicativo a = ComDuasCenas())
            {
                a.Tela("testar"); a.Esperar(500);
                a.Tela("compacto");
                Assert.False(a.Tela().Compacto);
                Assert.True(a.Tela().Teste.Rodando);
            }
        }
    }
}
