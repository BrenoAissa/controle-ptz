using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>O aplicativo inteiro sem janela: central, motor de verdade e câmera simulada, com relógio de mentira.</summary>
    internal sealed class Aplicativo : IDisposable
    {
        public long Agora = 1000;
        public readonly PastaTemporaria Pasta;
        public readonly Tomadas Tomadas;
        public readonly List<Pedido> Pedidos = new List<Pedido>();
        public Central Central { get; private set; }
        public readonly ObsDeMentira Obs;
        public Action CadaPasso;
        private MotorCamera _motor;
        private readonly bool _pastaPropria;

        public Aplicativo(PastaTemporaria pasta = null, Action<Recursos> muda = null, string chave = "usb-1111-2222", bool ligada = true, Func<ICamera, Func<long>, ICamera> monta = null, ObsDeMentira obs = null)
        {
            Obs = obs;
            _pastaPropria = pasta == null;
            Pasta = pasta ?? new PastaTemporaria();
            Tomadas = new Tomadas(() => Agora);
            Tomadas.Ligar("PTZ da igreja", chave, () => monta != null ? monta(new CameraSimulada(() => Agora), () => Agora) : muda == null ? (ICamera)new CameraSimulada(() => Agora) : new ComRecursos(new CameraSimulada(() => Agora), () => Agora, muda)).Ligado = ligada;
            Abrir();
        }

        public void Abrir()
        {
            var eventos = new Queue<Evento>();
            _motor = new MotorCamera(Tomadas, eventos.Enqueue);
            Central = new Central(p => { Pedidos.Add(p); _motor.Receber(p, Agora); }, new Armazem(Pasta.Caminho), () => Agora, Obs);
            if (Obs != null) { Obs.Central = Central; Obs.Agora = () => Agora; }
            _eventos = eventos;
            Central.Comecar();
            Esperar(500);
        }

        private Queue<Evento> _eventos;

        /// <summary>O processo do motor morreu e outro entrou no lugar, sem saber de nada.</summary>
        public void TrocarMotor()
        {
            _eventos.Clear();
            _motor = new MotorCamera(Tomadas, _eventos.Enqueue);
            Central.Receber(new Evento { Tipo = "reinicio" });
        }

        public void Esperar(long ms)
        {
            for (long fim = Agora + ms; Agora < fim;)
            {
                Agora += 10;
                _motor.Tick(Agora);
                while (_eventos.Count > 0) Central.Receber(_eventos.Dequeue());
                Obs?.Passo();
                if (Agora % 50 == 0) Central.Tick();
                CadaPasso?.Invoke();
            }
        }

        public void Desce(Tecla t) => Central.Tecla(t, true);
        public void Sobe(Tecla t) => Central.Tecla(t, false);
        public void Toque(Tecla t, long ms = 80) { Desce(t); Esperar(ms); Sobe(t); }
        public void Grave(int n) { Toque(Tecla.Dividir); Toque(Tecla.N0 + n); Esperar(200); }
        public void Tela(string a, Action<AcaoPainel> muda = null) { var x = new AcaoPainel { A = a }; muda?.Invoke(x); Central.Acao(x); }
        public Gravadora Camera => Tomadas.Aparelhos[0].Aberta;
        public int Pan => Camera.Ler(Eixo.Pan).Value;
        public int Tilt => Camera.Ler(Eixo.Tilt).Value;
        public int Zoom => Camera.Ler(Eixo.Zoom).Value;
        public EstadoPainel Tela() => Central.Estado();
        public string Mensagem => Tela().Mensagem;
        public TeclaPainel Numero(int n) => Tela().Teclas[n];
        public void Dispose() { if (_pastaPropria) Pasta.Dispose(); }
    }

    public class CentralTestes
    {
        [Fact]
        public void Gravar_acende_e_o_numero_guarda_a_cena()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Direita, 900);
                a.Esperar(1000);
                int gravado = a.Pan;
                Assert.True(gravado > 5);

                a.Toque(Tecla.Dividir);
                Assert.True(a.Tela().Gravando);
                Assert.Equal("Gravar em qual número?", a.Mensagem);
                a.Toque(Tecla.N4); a.Esperar(200);
                Assert.Contains("Gravado no 4: 🍞 Ceia", a.Mensagem);
                Assert.False(a.Tela().Gravando);
                Assert.True(a.Tela().Desfazer);
                Assert.Equal("pronta", a.Numero(4).Estado);

                a.Toque(Tecla.Esquerda, 1500);
                a.Esperar(500);
                Assert.True(a.Pan < gravado - 5);
                a.Toque(Tecla.N4);
                Assert.Contains("Indo para 🍞 Ceia", a.Mensagem);
                a.Esperar(4000);
                Assert.Equal(gravado, a.Pan);
                Assert.Contains("Em 🍞 Ceia", a.Mensagem);
                Assert.True(a.Numero(4).Atual);
            }
        }

        [Fact]
        public void Tocar_em_numero_sem_posicao_ensina_a_gravar_e_nao_mexe()
        {
            using (var a = new Aplicativo())
            {
                Assert.Equal("vazia", a.Numero(1).Estado);
                Assert.Equal("livre", a.Numero(9).Estado);
                a.Toque(Tecla.N1);
                a.Esperar(1000);
                Assert.Contains("aperte Gravar e depois o 1", a.Mensagem);
                Assert.Equal(0, a.Pan);
            }
        }

        [Fact]
        public void Soltar_depois_de_gravar_nao_manda_a_camera_ir()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Esperar(500);
                Assert.DoesNotContain(a.Pedidos, p => p.Tipo == "ir");
                Assert.Single(a.Pedidos, p => p.Tipo == "ler");
            }
        }

        [Fact]
        public void Segurar_o_numero_leva_a_camera_na_hora_e_nunca_grava()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                a.Pedidos.Clear();
                a.Desce(Tecla.N1); a.Esperar(50);
                Assert.Single(a.Pedidos, p => p.Tipo == "ir");
                a.Esperar(3000); a.Sobe(Tecla.N1); a.Esperar(1000);
                Assert.Single(a.Pedidos, p => p.Tipo == "ir");
                Assert.DoesNotContain(a.Pedidos, p => p.Tipo == "ler");
                Assert.Equal(0, a.Pan);
            }
        }

        [Fact]
        public void Gravar_vale_para_um_numero_so()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                a.Toque(Tecla.N1); a.Esperar(4000);
                Assert.Single(a.Pedidos, p => p.Tipo == "ler");
                Assert.Equal(0, a.Pan);
            }
        }

        [Fact]
        public void Gravar_de_novo_desiste()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Dividir); a.Toque(Tecla.Dividir);
                Assert.False(a.Tela().Gravando);
                Assert.Equal("Nada foi gravado", a.Mensagem);
                a.Toque(Tecla.N1); a.Esperar(300);
                Assert.DoesNotContain(a.Pedidos, p => p.Tipo == "ler");
            }
        }

        [Fact]
        public void Gravar_esquecido_se_apaga_sozinho()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Dividir); a.Esperar(15000);
                Assert.True(a.Tela().Gravando);
                a.Esperar(10000);
                Assert.False(a.Tela().Gravando);
                Assert.Equal("Nada foi gravado", a.Mensagem);
            }
        }

        [Fact]
        public void Da_para_mirar_com_o_gravar_aceso()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Dividir);
                a.Toque(Tecla.Direita, 30000);
                for (int i = 0; i < 3; i++) { a.Esperar(12000); a.Toque(i == 0 ? Tecla.Cima : i == 1 ? Tecla.Mais : Tecla.Vezes, 200); }
                a.Esperar(12000); a.Tela("scroll", x => x.N = 1); a.Esperar(12000);
                Assert.True(a.Tela().Gravando);
                a.Toque(Tecla.N2); a.Esperar(500);
                Assert.Contains("Gravado no 2", a.Mensagem);
            }
        }

        [Fact]
        public void Mirar_com_o_gravar_aceso_nao_troca_a_pergunta()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Toque(Tecla.Dividir);
                a.Tela("scroll", x => x.N = 1); a.Esperar(300);
                a.Toque(Tecla.Direita, 500); a.Esperar(300);
                Assert.Equal("Gravar em qual número?", a.Mensagem);
                Assert.False(a.Numero(1).Atual);
            }
        }

        [Fact]
        public void Gravar_sem_camera_avisa_e_nao_acende()
        {
            using (var a = new Aplicativo(ligada: false))
            {
                a.Toque(Tecla.Dividir);
                Assert.False(a.Tela().Gravando);
                Assert.Equal("Sem câmera conectada não dá para gravar.", a.Mensagem);
            }
        }

        [Fact]
        public void Perder_a_camera_apaga_o_gravar()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Dividir);
                a.Tomadas.Aparelhos[0].Ligado = false; a.Esperar(4000);
                Assert.False(a.Tela().Camera.Conectada);
                Assert.False(a.Tela().Gravando);
            }
        }

        [Fact]
        public void Gravar_e_mudar_nomes_nao_ficam_ligados_juntos()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Dividir);
                a.Tela("editar");
                Assert.Equal(new[] { true, false }, new[] { a.Tela().Editando, a.Tela().Gravando });
                a.Toque(Tecla.Dividir);
                Assert.Equal(new[] { false, true }, new[] { a.Tela().Editando, a.Tela().Gravando });
                Assert.Equal("Gravar em qual número?", a.Mensagem);
                a.Tela("testar"); a.Esperar(200);
                Assert.False(a.Tela().Gravando);
            }
        }

        [Fact]
        public void Desfazer_devolve_a_posicao_que_estava_no_numero()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                a.Grave(1);
                a.Tela("desfazer");
                Assert.False(a.Tela().Desfazer);
                a.Toque(Tecla.N1); a.Esperar(4000);
                Assert.Equal(0, a.Pan);
            }
        }

        [Fact]
        public void Presets_e_brilho_continuam_la_quando_o_programa_abre_de_novo()
        {
            using (var pasta = new PastaTemporaria())
            {
                int gravado;
                using (var a = new Aplicativo(pasta))
                {
                    a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                    gravado = a.Pan;
                    a.Grave(2);
                    a.Tela("brilho", x => x.N = 1);
                    a.Tela("brilho", x => x.N = 1);
                    a.Esperar(200);
                }
                using (var a = new Aplicativo(pasta))
                {
                    a.Toque(Tecla.N2); a.Esperar(4000);
                    Assert.Equal(gravado, a.Pan);
                    Assert.Equal(9, a.Camera.LerAjuste(Ajuste.Brilho));
                }
            }
        }

        [Fact]
        public void Posicao_gravada_em_uma_camera_nao_vale_para_outra()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta)) { a.Grave(2); }
                using (var a = new Aplicativo(pasta, chave: "usb-9999-0000"))
                {
                    Assert.Equal("vazia", a.Numero(2).Estado);
                    a.Toque(Tecla.N2); a.Esperar(300);
                    Assert.DoesNotContain(a.Pedidos, p => p.Tipo == "ir");
                }
            }
        }

        [Fact]
        public void Seta_segurada_continua_andando_e_para_ao_soltar()
        {
            using (var a = new Aplicativo())
            {
                a.Desce(Tecla.Direita);
                a.Esperar(1000); int um = a.Pan;
                a.Esperar(2000); int tres = a.Pan;
                Assert.True(tres > um + 10, $"{um} → {tres}");
                a.Sobe(Tecla.Direita);
                a.Esperar(100); int solto = a.Pan;
                a.Esperar(2000);
                Assert.InRange(a.Pan, solto, solto + 1);
            }
        }

        private static int Andar(int velocidade, bool shift)
        {
            using (var a = new Aplicativo())
            {
                a.Tela("velocidade", x => x.N = velocidade);
                if (shift) a.Desce(Tecla.Shift);
                a.Toque(Tecla.Direita, 2000);
                a.Esperar(500);
                return a.Pan;
            }
        }

        [Fact]
        public void Tartaruga_pessoa_corrida_e_shift_mudam_o_quanto_anda()
        {
            int devagar = Andar(0, false), normal = Andar(1, false), rapido = Andar(2, false), comShift = Andar(2, true);
            Assert.True(comShift >= 1 && comShift < normal / 3, $"shift {comShift}, normal {normal}");
            Assert.True(devagar < normal && normal < rapido, $"{devagar} {normal} {rapido}");
        }

        [Fact]
        public void Setas_opostas_se_anulam_e_duas_vizinhas_fazem_diagonal()
        {
            using (var a = new Aplicativo())
            {
                a.Desce(Tecla.Direita); a.Desce(Tecla.Esquerda);
                a.Esperar(800);
                Assert.InRange(a.Pan, -1, 1);
                a.Sobe(Tecla.Esquerda); a.Desce(Tecla.Cima);
                a.Esperar(1000);
                Assert.True(a.Pan > 3 && a.Tilt > 3, $"{a.Pan}/{a.Tilt}");
            }
        }

        [Fact]
        public void Mais_e_menos_dao_zoom_enquanto_apertados()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Mais, 1500); a.Esperar(600);
                int perto = a.Zoom;
                Assert.True(perto > 130, $"zoom {perto}");
                a.Esperar(1500);
                Assert.Equal(perto, a.Zoom);
                a.Toque(Tecla.Menos, 4000); a.Esperar(600);
                Assert.Equal(100, a.Zoom);
            }
        }

        [Fact]
        public void Scroll_e_barra_mexem_no_zoom()
        {
            using (var a = new Aplicativo())
            {
                a.Tela("scroll", x => x.N = 3); a.Esperar(1500);
                Assert.InRange(a.Zoom, 121, 124);
                a.Tela("zoomPara", x => x.X = 1); a.Esperar(4000);
                Assert.Equal(2000, a.Zoom);
            }
        }

        [Fact]
        public void Enter_centraliza_e_virgula_volta()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Direita, 1000); a.Esperar(1000);
                int longe = a.Pan;
                a.Toque(Tecla.Enter); a.Esperar(4000);
                Assert.Equal(0, a.Pan);
                Assert.Equal("No centro", a.Mensagem);
                a.Toque(Tecla.Virgula); a.Esperar(4000);
                Assert.Equal(longe, a.Pan);
            }
        }

        [Fact]
        public void Asterisco_trava_e_solta_o_foco()
        {
            using (var a = new Aplicativo())
            {
                a.Toque(Tecla.Vezes); a.Esperar(300);
                Assert.False(a.Camera.LerFocoAutomatico());
                Assert.Contains("travado", a.Mensagem);
                a.Toque(Tecla.Vezes); a.Esperar(300);
                Assert.True(a.Camera.LerFocoAutomatico());
            }
        }

        [Fact]
        public void Desligar_o_modo_camera_no_meio_do_movimento_para_a_camera()
        {
            using (var a = new Aplicativo())
            {
                a.Desce(Tecla.Direita); a.Esperar(800);
                a.Central.DefinirModo(false);
                a.Esperar(100); int parou = a.Pan;
                a.Esperar(1500);
                Assert.InRange(a.Pan, parou, parou + 1);
                Assert.False(a.Tela().Modo);
            }
        }

        [Fact]
        public void Joystick_da_tela_para_se_a_tela_travar()
        {
            using (var a = new Aplicativo())
            {
                for (int i = 0; i < 8; i++) { a.Tela("joystick", x => { x.X = 1; x.Y = 0; }); a.Esperar(100); }
                Assert.True(a.Pan > 5);
                a.Esperar(700); int parou = a.Pan;
                a.Esperar(2000);
                Assert.Equal(parou, a.Pan);
            }
        }

        [Fact]
        public void Botao_da_tela_segurado_solta_se_a_tela_travar()
        {
            using (var a = new Aplicativo())
            {
                a.Tela("tecla", x => { x.K = "Direita"; x.D = true; });
                for (int i = 0; i < 10; i++) { a.Tela("vivo"); a.Esperar(100); }
                int andando = a.Pan;
                Assert.True(andando > 5);
                a.Esperar(1000); int parou = a.Pan;
                a.Esperar(2000);
                Assert.Equal(parou, a.Pan);
            }
        }

        [Fact]
        public void Trocar_nome_e_emoji_fica_guardado()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta))
                {
                    a.Tela("editar");
                    a.Toque(Tecla.N9);
                    Assert.Equal(9, a.Tela().Selecionada);
                    a.Tela("nome", x => x.V = "Oração");
                    a.Tela("emoji", x => x.V = "🙏");
                    a.Tela("editar");
                    Assert.DoesNotContain(a.Pedidos, p => p.Tipo == "ler");
                }
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal(new[] { "Oração", "🙏", "vazia" }, new[] { a.Numero(9).Nome, a.Numero(9).Emoji, a.Numero(9).Estado });
                }
            }
        }

        [Fact]
        public void Liberar_uma_tecla_apaga_nome_e_posicao_e_da_para_desfazer()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Tela("editar"); a.Toque(Tecla.N1); a.Tela("apagar");
                Assert.Equal("livre", a.Numero(1).Estado);
                a.Tela("desfazer");
                Assert.Equal("pronta", a.Numero(1).Estado);
                Assert.Equal("Púlpito", a.Numero(1).Nome);
            }
        }

        [Fact]
        public void Camera_desligada_avisa_e_os_presets_continuam_na_tela()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Tomadas.Aparelhos[0].Ligado = false;
                a.Esperar(4000);
                Assert.False(a.Tela().Camera.Conectada);
                Assert.Equal("pronta", a.Numero(1).Estado);
                a.Toque(Tecla.N1); a.Esperar(100);
                Assert.Contains("câmera", a.Mensagem.ToLowerInvariant());

                a.Tomadas.Aparelhos[0].Ligado = true;
                a.Esperar(4000);
                Assert.True(a.Tela().Camera.Conectada);
            }
        }

        [Fact]
        public void De_dois_numeros_quase_juntos_vale_o_ultimo()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                int gravado = a.Pan;
                a.Grave(2);
                a.Desce(Tecla.N1); a.Esperar(60); a.Desce(Tecla.N2); a.Esperar(60);
                a.Sobe(Tecla.N1); a.Esperar(60); a.Sobe(Tecla.N2); a.Esperar(4000);
                Assert.Equal(gravado, a.Pan);
                Assert.True(a.Numero(2).Atual);
            }
        }

        [Fact]
        public void Por_visca_o_numero_usa_a_memoria_da_camera()
        {
            using (var a = new Aplicativo(muda: r => r.PresetsNaCamera = true))
            {
                a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                int gravado = a.Pan;
                a.Grave(3);
                a.Toque(Tecla.Esquerda, 1500); a.Esperar(500);
                a.Toque(Tecla.N3); a.Esperar(4000);
                Assert.Equal(gravado, a.Pan);
                Assert.DoesNotContain(a.Pedidos, p => p.Tipo == "ir");
            }
        }

        [Fact]
        public void Por_visca_avisa_que_as_cenas_precisam_ser_gravadas_na_camera()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta, r => r.PresetsNaCamera = true))
                {
                    Assert.Equal("Por VISCA, as cenas ficam na memória da câmera. Aperte Gravar e depois o número.", a.Mensagem);
                    Assert.Equal("vazia", a.Numero(3).Estado);
                    a.Grave(3);
                    Assert.Equal("pronta", a.Numero(3).Estado);
                }
                using (var a = new Aplicativo(pasta, r => r.PresetsNaCamera = true))
                    Assert.Equal(new[] { "pronta", "vazia" }, new[] { a.Numero(3).Estado, a.Numero(4).Estado });
            }
        }

        [Fact]
        public void Por_visca_o_preset_gravado_pelo_controle_remoto_tambem_atende()
        {
            using (var a = new Aplicativo(muda: r => r.PresetsNaCamera = true))
            {
                a.Toque(Tecla.N5);
                Pedido p = a.Pedidos.Last(x => x.Tipo == "memoria");
                Assert.Equal(new object[] { 5, false }, new object[] { p.N, p.Liga });
            }
        }

        [Fact]
        public void Endereco_visca_fica_na_lista_para_alternar_com_o_usb()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta))
                {
                    a.Tela("camera", x => x.V = "rede:192.168.1.50:1259"); a.Esperar(300);
                    a.Tela("camera", x => x.V = "auto"); a.Esperar(500);
                }
                using (var a = new Aplicativo(pasta))
                {
                    a.Tela("cameras"); a.Esperar(100);
                    Assert.True(a.Tela().Camera.Conectada);
                    Assert.Equal("VISCA em 192.168.1.50:1259", Assert.Single(a.Tela().Cameras, c => c.Id == "rede:192.168.1.50:1259").Nome);
                }
            }
        }

        [Fact]
        public void Teste_da_camera_mostra_o_relatorio_no_painel()
        {
            using (var a = new Aplicativo())
            {
                a.Tela("testar"); a.Esperar(3000);
                Assert.True(a.Tela().Teste.Rodando);
                a.Esperar(90000);
                Assert.False(a.Tela().Teste.Rodando);
                Assert.Contains("✅ Presets", a.Tela().Teste.Relatorio);
            }
        }

        [Fact]
        public void Numero_apertado_com_a_seta_ainda_no_dedo_vai_ate_o_preset()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Desce(Tecla.Direita); a.Esperar(1000);
                a.Toque(Tecla.N1); a.Esperar(4000);
                Assert.Equal(0, a.Pan);
                Assert.True(a.Numero(1).Atual);
                a.Sobe(Tecla.Direita); a.Esperar(500);
                Assert.True(a.Numero(1).Atual);
            }
        }

        [Fact]
        public void Mexer_na_seta_tira_o_destaque_do_preset()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                Assert.True(a.Numero(1).Atual);
                a.Toque(Tecla.Direita, 300);
                Assert.False(a.Numero(1).Atual);
            }
        }

        [Fact]
        public void Fechar_o_programa_guarda_o_nome_que_estava_sendo_digitado()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta))
                {
                    a.Tela("editar"); a.Toque(Tecla.N9);
                    a.Tela("nome", x => x.V = "Oração");
                    a.Central.Encerrar();
                }
                using (var a = new Aplicativo(pasta)) Assert.Equal("Oração", a.Numero(9).Nome);
            }
        }

        [Fact]
        public void Digitar_um_nome_nao_gasta_as_copias_de_seguranca()
        {
            using (var a = new Aplicativo())
            {
                a.Grave(1);
                a.Tela("editar"); a.Toque(Tecla.N1);
                for (int i = 1; i <= 8; i++) { a.Tela("nome", x => x.V = "Pregação".Substring(0, i)); a.Esperar(200); }
                a.Tela("editar");
                a.Esperar(3000);
                string copias = a.Pasta.De("copias");
                int quantas = System.IO.Directory.Exists(copias) ? System.IO.Directory.GetFiles(copias, "presets-*.json").Length : 0;
                Assert.InRange(quantas, 0, 1);
                Assert.Equal("Pregação", a.Numero(1).Nome);
            }
        }

        [Fact]
        public void Contraluz_e_modo_de_imagem_ligam_e_sao_lembrados()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta))
                {
                    a.Tela("contraluz"); a.Tela("imagem"); a.Esperar(300);
                    Assert.True(a.Tela().Camera.Contraluz);
                    Assert.Equal("viva", a.Tela().Camera.Imagem);
                }
                using (var a = new Aplicativo(pasta))
                {
                    Assert.True(a.Tela().Camera.Contraluz);
                    Assert.Equal("viva", a.Tela().Camera.Imagem);
                    a.Tela("contraluz"); a.Esperar(300);
                    Assert.False(a.Tela().Camera.Contraluz);
                }
            }
        }

        [Fact]
        public void Brilho_guardado_de_uma_camera_nao_vai_para_outra()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta)) { a.Tela("brilho", x => x.N = 1); a.Esperar(200); }
                using (var a = new Aplicativo(pasta, chave: "usb-9999-0000")) Assert.Equal(7, a.Camera.LerAjuste(Ajuste.Brilho));
            }
        }

        [Fact]
        public void Escolher_outra_camera_na_lista_fica_lembrado()
        {
            using (var pasta = new PastaTemporaria())
            {
                Func<Aplicativo> abrir = () =>
                {
                    var a = new Aplicativo(pasta);
                    a.Tomadas.Ligar("Câmera do coral", "usb-5555-6666", () => new CameraSimulada(() => a.Agora));
                    return a;
                };
                using (Aplicativo a = abrir())
                {
                    a.Tela("cameras"); a.Esperar(100);
                    Assert.Equal(new[] { "PTZ da igreja", "Câmera do coral" }, a.Tela().Cameras.Select(c => c.Nome));
                    a.Tela("camera", x => x.V = "usb:usb-5555-6666"); a.Esperar(500);
                    Assert.Equal("Câmera do coral", a.Tela().Camera.Nome);
                }
                using (Aplicativo a = abrir())
                {
                    a.Esperar(4000);
                    Assert.Equal("Câmera do coral", a.Tela().Camera.Nome);
                }
            }
        }

        [Fact]
        public void Velocidade_e_janela_fixada_sao_lembradas()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal(1, a.Tela().Velocidade);
                    a.Tela("velocidade", x => x.N = 2); a.Tela("fixar"); a.Esperar(200);
                    a.Desce(Tecla.Shift);
                    Assert.Equal(0, a.Tela().Velocidade);
                }
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal(2, a.Tela().Velocidade);
                    Assert.True(a.Tela().Fixa);
                }
            }
        }

        [Fact]
        public void Preset_estragado_no_disco_avisa_que_voltou_pela_copia()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta)) { a.Grave(1); a.Grave(2); }
                System.IO.File.WriteAllText(pasta.De("presets.json"), "{");
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal("pronta", a.Numero(1).Estado);
                    Assert.Contains("cópia", a.Mensagem);
                }
            }
        }

        [Fact]
        public void Motor_trocado_no_meio_do_culto_reconecta_com_o_mesmo_brilho()
        {
            using (var a = new Aplicativo())
            {
                a.Tela("brilho", x => x.N = 1); a.Esperar(200);
                a.Desce(Tecla.Direita); a.Esperar(300);
                a.TrocarMotor();
                Assert.False(a.Tela().Camera.Conectada);
                a.Esperar(1000);
                Assert.True(a.Tela().Camera.Conectada);
                Assert.Equal(8, a.Camera.LerAjuste(Ajuste.Brilho));
            }
        }

        [Fact]
        public void Motor_que_morre_com_a_seta_apertada_nao_deixa_a_camera_girando()
        {
            using (var a = new Aplicativo())
            {
                var ptz = new CameraSimulada(() => a.Agora); // a mesma câmera para os dois motores
                a.Tomadas.Aparelhos[0].Cria = () => ptz;
                a.Tela("camera", x => x.V = "auto"); a.Esperar(500);
                a.Desce(Tecla.Direita); a.Esperar(400);
                a.TrocarMotor();
                a.Sobe(Tecla.Direita); a.Esperar(700);

                int parou = a.Pan;
                Assert.InRange(parou, 1, 169);
                a.Esperar(1000);
                Assert.Equal(parou, a.Pan);
            }
        }

        [Fact]
        public void Aviso_do_teclado_aparece_e_some()
        {
            using (var a = new Aplicativo())
            {
                a.Central.DefinirAviso("O OBS está como administrador.");
                Assert.Equal("O OBS está como administrador.", a.Tela().Aviso);
                a.Central.DefinirAviso(null);
                Assert.Null(a.Tela().Aviso);
            }
        }

        [Fact]
        public void Botao_de_parar_interrompe_o_teste_da_camera()
        {
            using (var a = new Aplicativo())
            {
                a.Tela("testar"); a.Esperar(2000);
                Assert.True(a.Tela().Teste.Rodando);
                a.Tela("pararTeste"); a.Esperar(200);
                Assert.Null(a.Tela().Teste);
                Assert.False(a.Tela().Camera.Testando);
            }
        }

        [Fact]
        public void Tudo_que_a_tela_manda_a_central_entende()
        {
            string html;
            using (var leitor = new System.IO.StreamReader(typeof(Central).Assembly.GetManifestResourceStream("painel.html"))) html = leitor.ReadToEnd();
            string[] daJanela = { "modo", "digitando", "copiar", "pronta" };
            IEnumerable<string> nomes = System.Text.RegularExpressions.Regex.Matches(html, @"manda\('(\w+)'|data-[ap]=""(\w+)""").Cast<System.Text.RegularExpressions.Match>()
                .Select(m => m.Groups[1].Value + m.Groups[2].Value).Distinct().Except(daJanela);
            Assert.True(nomes.Count() > 15, string.Join(" ", nomes));
            using (var a = new Aplicativo())
                foreach (string nome in nomes) a.Tela(nome);
        }

        [Fact]
        public void Emoji_aparece_so_no_nome_das_cenas()
        {
            using (var a = new Aplicativo(muda: ComFuncoes))
            {
                string[] dasCenas = a.Tela().Teclas.Where(t => t.Emoji != null).Select(t => t.Emoji).ToArray();
                var falas = new HashSet<string>();
                void Ouvir(int ms = 0) { falas.Add(a.Mensagem); if (ms > 0) { a.Esperar(ms); falas.Add(a.Mensagem); } }

                Ouvir();
                a.Toque(Tecla.Direita, 500); Ouvir();
                a.Grave(1); Ouvir();
                a.Toque(Tecla.Cima, 500); a.Toque(Tecla.N1); Ouvir(2000);
                a.Tela("scroll", x => x.N = 2); Ouvir(100);
                foreach (Tecla t in new[] { Tecla.Enter, Tecla.Virgula, Tecla.Vezes, Tecla.Vezes, Tecla.Dividir, Tecla.Dividir }) { a.Toque(t); Ouvir(3000); }
                foreach (string acao in "brilho contraluz contraluz imagem focoPasso seguir seguir menu menu dormir dormir recalibrar editar editar fixar fixar".Split(' ')) { a.Tela(acao, x => x.N = 1); Ouvir(500); }
                a.Tela("editar"); a.Toque(Tecla.N1); Ouvir(); a.Tela("apagar"); Ouvir(); a.Tela("desfazer"); Ouvir(); a.Tela("editar");
                a.Central.DefinirModo(false); Ouvir(); a.Central.DefinirModo(true); Ouvir();
                a.Esperar(10000); a.Tela("testar"); a.Esperar(60000); Ouvir();

                Assert.True(falas.Count > 20, string.Join(" | ", falas));
                Assert.DoesNotContain(falas, f => System.Text.RegularExpressions.Regex.IsMatch(dasCenas.Aggregate(f, (x, e) => x.Replace(e, "")), @"[\u2190-\u21FF\u2300-\u27BF\u2B00-\u2BFF\uFE0F]|[\uD83C-\uD83E][\uDC00-\uDFFF]"));
            }
        }

        [Fact]
        public void Sem_camera_o_visor_nao_diz_que_ainda_esta_procurando()
        {
            using (var a = new Aplicativo(ligada: false))
            {
                Assert.StartsWith("Nenhuma câmera no USB.", a.Tela().Camera.Problema);
                Assert.Equal(a.Tela().Camera.Problema, a.Mensagem);

                a.Tela("editar"); a.Tela("editar"); a.Esperar(3000);
                Assert.Equal("Pronto, nomes guardados", a.Mensagem);
            }
        }

        [Fact]
        public void Motor_trocado_durante_a_procura_nao_deixa_o_visor_dizendo_que_reconecta()
        {
            using (var a = new Aplicativo(ligada: false))
            {
                a.Tela("camera", x => x.V = "auto");
                a.TrocarMotor();
                Assert.Equal("Reconectando a câmera…", a.Mensagem);
                a.Esperar(600);
                Assert.StartsWith("Nenhuma câmera no USB.", a.Mensagem);
            }
        }

        [Fact]
        public void Na_primeira_vez_ensina_a_gravar()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal("Mire com as setas, aperte Gravar e depois o número da cena.", a.Mensagem);
                    a.Grave(1);
                }
                using (var a = new Aplicativo(pasta)) Assert.Equal("PTZ da igreja conectada", a.Mensagem);
            }
        }

        [Fact]
        public void Lados_trocados_viram_as_setas_e_a_bolinha_so_no_eixo_escolhido()
        {
            using (var a = new Aplicativo())
            {
                Assert.Equal("", a.Tela().Trocados);
                a.Tela("trocar", x => x.V = "x");
                Assert.Equal("x", a.Tela().Trocados);

                a.Toque(Tecla.Direita, 900); a.Esperar(1000);
                Assert.True(a.Pan < -5, "pan " + a.Pan);
                a.Toque(Tecla.Cima, 900); a.Esperar(1000);
                Assert.True(a.Tilt > 5, "tilt " + a.Tilt);

                int pan = a.Pan;
                for (int i = 0; i < 8; i++) { a.Tela("joystick", x => { x.X = -1; x.Y = 0; }); a.Esperar(100); }
                a.Esperar(1000);
                Assert.True(a.Pan > pan + 5, "pan " + a.Pan);
            }
        }

        /// <summary>Gira normalmente e ignora a posição: o contrário da câmera da igreja.</summary>
        private sealed class IgnoraAPosicao : Gravadora
        {
            public IgnoraAPosicao(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
            public override void Apontar(Eixo eixo, int valor) { if (eixo == Eixo.Zoom) base.Apontar(eixo, valor); }
        }

        private static string[] SabeQueSoAndaPorPosicao(Aplicativo a) => a.Pedidos.Last(p => p.Tipo == "abrir").PorPosicao;

        [Fact]
        public void Como_a_camera_anda_fica_guardado_de_um_dia_para_o_outro()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta, monta: (c, t) => new IgnoraOGiro(c, t)))
                {
                    Assert.Empty(SabeQueSoAndaPorPosicao(a));
                    a.Toque(Tecla.Direita, 4000); a.Esperar(1500);
                    a.Central.Encerrar();
                }
                using (var a = new Aplicativo(pasta, monta: (c, t) => new IgnoraOGiro(c, t)))
                {
                    Assert.Equal(new[] { "usb-1111-2222" }, SabeQueSoAndaPorPosicao(a));
                    a.Toque(Tecla.Direita, 300); a.Esperar(1000);
                    Assert.InRange(a.Pan, 4, 9);
                }
                using (var a = new Aplicativo(pasta, monta: (c, t) => new IgnoraAPosicao(c, t))) // mudou de ideia: agora só gira
                {
                    a.Toque(Tecla.Direita, 5000); a.Esperar(1500);
                    Assert.True(a.Pan > 5, "pan " + a.Pan);
                    a.Central.Encerrar();
                }
                using (var a = new Aplicativo(pasta)) Assert.Empty(SabeQueSoAndaPorPosicao(a));
            }
        }

        [Fact]
        public void Escolher_a_camera_de_novo_na_lista_faz_descobrir_outra_vez_como_ela_anda()
        {
            using (var a = new Aplicativo(monta: (c, t) => new IgnoraOGiro(c, t)))
            {
                a.Toque(Tecla.Direita, 4000); a.Esperar(1500);
                a.TrocarMotor();
                Assert.Equal(new[] { "usb-1111-2222" }, SabeQueSoAndaPorPosicao(a));
                a.Esperar(500);
                a.Tela("camera", x => x.V = "usb:usb-1111-2222");
                Assert.Empty(SabeQueSoAndaPorPosicao(a));
            }
        }

        [Fact]
        public void Lados_trocados_ficam_guardados_para_aquela_camera()
        {
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta)) { a.Tela("trocar", x => x.V = "y"); a.Tela("trocar", x => x.V = "x"); a.Esperar(300); }
                using (var a = new Aplicativo(pasta, chave: "usb-3333-4444")) Assert.Equal("", a.Tela().Trocados);
                using (var a = new Aplicativo(pasta))
                {
                    Assert.Equal("xy", a.Tela().Trocados);
                    a.Tela("trocar", x => x.V = "x");
                    Assert.Equal("y", a.Tela().Trocados);
                }
            }
        }

        [Fact]
        public void Menu_da_camera_anda_para_o_lado_da_seta_mesmo_com_os_lados_trocados()
        {
            using (var a = new Aplicativo(muda: ComFuncoes))
            {
                a.Tela("trocar", x => x.V = "x");
                a.Tela("menu"); a.Esperar(300);
                Assert.True(a.Tela().Camera.MenuAberto);
                a.Pedidos.Clear();
                a.Toque(Tecla.Direita, 200);
                Assert.True(a.Pedidos.First(p => p.Tipo == "mover").X > 0);
            }
        }

        /// <summary>O que só a conexão VISCA tem.</summary>
        private static void ComFuncoes(Recursos r) => r.Seguir = r.Menu = r.Dormir = r.Recalibrar = true;

        /// <summary>Câmera USB que só aceita brilho: na tela, todo o resto aparece com cadeado.</summary>
        private static Aplicativo SoComBrilho()
        {
            var a = new Aplicativo(muda: r =>
            {
                r.Pan = r.Tilt = r.Zoom = r.Foco = r.Contraluz = r.Contraste = r.Saturacao = null;
                r.VelocidadePan = r.VelocidadeTilt = r.VelocidadeZoom = r.VelocidadeFoco = 0;
                r.FocoAutomatico = false;
            });
            a.Tela("camera", x => x.V = "usb:usb-1111-2222"); a.Esperar(500);
            Assert.True(a.Tela().Camera.Conectada);
            a.Pedidos.Clear();
            return a;
        }

        [Theory]
        [InlineData("Direita")]
        [InlineData("Mais")]
        [InlineData("Enter")]
        [InlineData("Virgula")]
        [InlineData("Dividir")]
        [InlineData("Vezes")]
        [InlineData("N1")]
        public void Tecla_do_que_a_conexao_nao_faz_fica_quieta(string nome)
        {
            using (Aplicativo a = SoComBrilho())
            {
                string antes = a.Mensagem;
                var tecla = (Tecla)Enum.Parse(typeof(Tecla), nome);
                a.Desce(tecla); a.Esperar(500);
                Assert.False(a.Tela().Gravando);
                a.Esperar(700); a.Sobe(tecla); a.Esperar(300);
                Assert.Equal(antes, a.Mensagem);
                Assert.Empty(a.Pedidos);
            }
        }

        [Theory]
        [InlineData("joystick")]
        [InlineData("scroll")]
        [InlineData("zoomPara")]
        [InlineData("contraluz")]
        [InlineData("imagem")]
        [InlineData("focoPasso")]
        [InlineData("seguir")]
        [InlineData("menu")]
        [InlineData("dormir")]
        [InlineData("recalibrar")]
        public void Botao_do_que_a_conexao_nao_faz_fica_quieto(string acao)
        {
            using (Aplicativo a = SoComBrilho())
            {
                string antes = a.Mensagem;
                a.Tela(acao, x => { x.N = 1; x.X = 0.5; }); a.Esperar(300);
                Assert.Equal(antes, a.Mensagem);
                Assert.Empty(a.Pedidos);

                a.Tela("brilho", x => x.N = 1); a.Esperar(100);
                Assert.Equal("Brilho +1", a.Mensagem);
            }
        }

        [Fact]
        public void Camera_que_nao_informa_a_posicao_se_move_mas_as_cenas_ficam_quietas()
        {
            using (var a = new Aplicativo(muda: r => { r.Pan = r.Tilt = null; r.VelocidadePan = r.VelocidadeTilt = 10; }))
            {
                a.Toque(Tecla.Direita, 300); a.Esperar(300);
                Assert.Contains(a.Pedidos, p => p.Tipo == "mover");
                a.Pedidos.Clear();
                a.Toque(Tecla.N1); a.Esperar(100); a.Grave(1); a.Esperar(100);
                Assert.Equal("Movendo na mão", a.Mensagem);
                Assert.Empty(a.Pedidos);
            }
        }

        [Fact]
        public void Nome_da_cena_pode_mudar_mesmo_com_a_cena_travada()
        {
            using (Aplicativo a = SoComBrilho())
            {
                a.Tela("editar"); a.Toque(Tecla.N1);
                Assert.Equal(1, a.Tela().Selecionada);
                a.Tela("nome", x => x.V = "Altar");
                Assert.Equal("Altar", a.Numero(1).Nome);
            }
        }

        [Fact]
        public void Ip_errado_nao_solta_a_camera_que_esta_funcionando()
        {
            using (var a = new Aplicativo())
            {
                a.Pedidos.Clear();
                a.Tela("camera", x => x.V = "rede:192.168.1"); a.Esperar(300);
                Assert.Contains("Digite o IP", a.Mensagem);
                Assert.True(a.Tela().Camera.Conectada);
                Assert.Equal("auto", a.Tela().Escolhida);
                a.Tela("cameras"); a.Esperar(100);
                Assert.DoesNotContain(a.Tela().Cameras, c => c.Id.StartsWith("rede:"));
            }
        }
    }
}
