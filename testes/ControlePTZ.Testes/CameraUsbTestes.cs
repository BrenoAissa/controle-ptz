using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;
using ControlePTZ.Motor.Usb;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>
    /// Imita o driver de vídeo USB do Windows com os defeitos já medidos em câmeras reais
    /// (extolhim8/ptz-camera-controller, docs/HARDWARE.md).
    /// </summary>
    internal sealed class DriverImitado : IControlesUsb
    {
        private const int Recusado = unchecked((int)0x80070057), NaoExiste = unchecked((int)0x80070490);

        public sealed class Controle { public int Min, Max, Passo = 1, Padrao, Capacidades = 2, Valor, Bandeiras = 2; }

        public readonly Dictionary<int, Controle> Camera = new Dictionary<int, Controle>();
        public readonly Dictionary<int, Controle> Imagem = new Dictionary<int, Controle>();
        /// <summary>Bandeiras aceitas no comando de velocidade e as que realmente param o motor.</summary>
        public int[] Aceitas = { 0x12, 0x10, 0x0, 0x2 }, QueParam = { 0x12, 0x10, 0x0 };
        public int[] AceitasNoCaminhoDireto = new int[0];
        /// <summary>Bandeiras aceitas no pedido que leva pan e tilt juntos (controle 17). Nulo: o driver não tem esse controle.</summary>
        public int[] AceitasJunto;
        /// <summary>Com um eixo por pedido, responde que aceitou e não faz nada.</summary>
        public bool IgnoraUmEixoSozinho;
        /// <summary>Única bandeira que move a câmera; as outras são aceitas e ignoradas.</summary>
        public int? SoAndaCom;
        public readonly Dictionary<int, int> Andando = new Dictionary<int, int>();
        public int Recusas;
        public bool Desligada;

        public string Nome => "Câmera imitada";
        public bool Presente => !Desligada;

        public int Faixa(bool imagem, int id, out int min, out int max, out int passo, out int padrao, out int capacidades)
        {
            min = max = passo = padrao = capacidades = 0;
            if (Desligada || !(imagem ? Imagem : Camera).TryGetValue(id, out Controle c)) return NaoExiste;
            min = c.Min; max = c.Max; passo = c.Passo; padrao = c.Padrao; capacidades = c.Capacidades;
            return 0;
        }

        public int Ler(bool imagem, int id, out int valor, out int bandeiras)
        {
            valor = bandeiras = 0;
            if (Desligada || !(imagem ? Imagem : Camera).TryGetValue(id, out Controle c)) return NaoExiste;
            valor = c.Valor; bandeiras = c.Bandeiras;
            return 0;
        }

        public int Definir(bool imagem, int id, int valor, int bandeiras)
        {
            if (Desligada || !(imagem ? Imagem : Camera).TryGetValue(id, out Controle c)) return NaoExiste;
            if (!imagem && id >= 10) return Velocidade(id, valor, bandeiras, Aceitas);
            if (valor < c.Min || valor > c.Max) return Recusado;
            c.Valor = valor; c.Bandeiras = bandeiras;
            return 0;
        }

        public int DefinirDireto(int id, int valor, int bandeiras, int segundo)
        {
            if (id != 17) return Velocidade(id, valor, bandeiras, AceitasNoCaminhoDireto);
            if (Desligada || AceitasJunto == null) return NaoExiste;
            if (!AceitasJunto.Contains(bandeiras)) return Recusado;
            foreach (KeyValuePair<int, int> eixo in new Dictionary<int, int> { [10] = valor, [11] = segundo })
                if (eixo.Value != 0) Andando[eixo.Key] = eixo.Value; else Andando.Remove(eixo.Key);
            return 0;
        }

        private int Velocidade(int id, int valor, int bandeiras, int[] aceitas)
        {
            if (!aceitas.Contains(bandeiras)) { Recusas++; return Recusado; }
            if (IgnoraUmEixoSozinho || (SoAndaCom != null && SoAndaCom != bandeiras)) return 0;
            if (valor != 0) Andando[id] = valor;
            else if (QueParam.Contains(bandeiras)) Andando.Remove(id);
            return 0;
        }

        public void Dispose() { }

        public static DriverImitado Ptz(int velMin = 1, int velMax = 24) => new DriverImitado
        {
            Camera =
            {
                [0] = new Controle { Min = -170, Max = 170 },
                [1] = new Controle { Min = -30, Max = 90 },
                [3] = new Controle { Min = 100, Max = 2000, Padrao = 100, Valor = 100 },
                [6] = new Controle { Min = 0, Max = 255, Capacidades = 3, Valor = 40, Bandeiras = 1 },
                [10] = new Controle { Min = velMin, Max = velMax },
                [11] = new Controle { Min = velMin, Max = Math.Min(velMax, 20) }
            },
            Imagem =
            {
                [0] = new Controle { Min = 0, Max = 14, Padrao = 7, Valor = 7 },
                [8] = new Controle { Min = 0, Max = 1 }
            }
        };
    }

    public class CameraUsbTestes
    {
        private const int Pan = 10, Tilt = 11;

        [Fact]
        public void Anda_e_para_em_camera_que_ignora_a_parada_com_a_bandeira_comum()
        {
            DriverImitado driver = DriverImitado.Ptz(1, 1);
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 1);
            Assert.Equal(1, driver.Andando[Pan]);
            camera.Girar(Eixo.Pan, 0);
            Assert.Empty(driver.Andando);
        }

        [Theory]
        [InlineData(0x12)]
        [InlineData(0x10)]
        [InlineData(0x0)]
        public void Acha_a_bandeira_que_o_driver_aceita_e_nao_erra_de_novo(int unica)
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Aceitas = driver.QueParam = new[] { unica };
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Tilt, -3);
            Assert.Equal(-3, driver.Andando[Tilt]);
            int recusas = driver.Recusas;
            camera.Girar(Eixo.Tilt, 0);
            Assert.Empty(driver.Andando);
            Assert.Equal(recusas, driver.Recusas);
        }

        [Fact]
        public void Usa_o_caminho_direto_do_driver_quando_o_comum_recusa()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Aceitas = new int[0];
            driver.AceitasNoCaminhoDireto = driver.QueParam = new[] { 0x10 };
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 5);
            Assert.Equal(5, driver.Andando[Pan]);
            camera.Girar(Eixo.Pan, 0);
            Assert.Empty(driver.Andando);
        }

        [Fact]
        public void Camera_que_para_de_um_jeito_e_anda_de_outro_continua_andando()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Aceitas = new[] { 0x12 };
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 0); // a primeira ordem depois de reconectar é a parada
            driver.Aceitas = new[] { 0x10 };
            camera.Girar(Eixo.Pan, 5);
            Assert.Equal(5, driver.Andando[Pan]);
        }

        [Fact]
        public void Insistir_na_parada_procura_a_bandeira_que_para_de_verdade()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.QueParam = new[] { 0x0 };
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 5);
            camera.Girar(Eixo.Pan, 0);
            Assert.NotEmpty(driver.Andando);

            camera.InsistirParada();
            Assert.Empty(driver.Andando);

            // Depois de aprender, a próxima parada comum já funciona.
            camera.Girar(Eixo.Tilt, 5);
            camera.Girar(Eixo.Tilt, 0);
            Assert.Empty(driver.Andando);
        }

        [Fact]
        public void Camera_que_ignora_um_eixo_sozinho_anda_com_os_dois_no_mesmo_pedido()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.IgnoraUmEixoSozinho = true;
            driver.AceitasJunto = new[] { 0x10 };
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 5);
            Assert.Empty(driver.Andando);

            Assert.True(camera.OutroGiro());
            camera.Girar(Eixo.Pan, 5);
            camera.Girar(Eixo.Tilt, -3);
            Assert.Equal(new[] { 5, -3 }, new[] { driver.Andando[Pan], driver.Andando[Tilt] });
            camera.Girar(Eixo.Pan, 0);
            Assert.Equal(new[] { Tilt }, driver.Andando.Keys);
            camera.Girar(Eixo.Tilt, 0);
            Assert.Empty(driver.Andando);
        }

        [Theory]
        [InlineData(0x10)]
        [InlineData(0x0)]
        [InlineData(0x2)]
        public void Camera_que_aceita_tudo_e_so_anda_com_uma_bandeira_acaba_andando(int unica)
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.SoAndaCom = unica;
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 5);
            while (driver.Andando.Count == 0)
            {
                Assert.True(camera.OutroGiro(), "acabaram os comandos e ela não andou");
                camera.Girar(Eixo.Pan, 5);
            }
            Assert.Equal(5, driver.Andando[Pan]);
        }

        [Fact]
        public void Depois_do_ultimo_comando_de_girar_volta_ao_primeiro()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.AceitasJunto = new[] { 0x10, 0x12 };
            driver.SoAndaCom = 0x12; // o primeiro da lista
            var camera = new CameraUsb(driver);
            int outros = 0;
            while (camera.OutroGiro()) Assert.True(++outros < 10, "não acaba nunca");
            Assert.Equal(5, outros);
            Assert.Equal("", camera.Giro);
            camera.Girar(Eixo.Pan, 5);
            Assert.Equal(5, driver.Andando[Pan]);
        }

        [Fact]
        public void Driver_que_recusa_os_outros_comandos_nao_gasta_tempo_com_eles()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Aceitas = new[] { 0x12 };
            var camera = new CameraUsb(driver);
            camera.Girar(Eixo.Pan, 5);
            Assert.False(camera.OutroGiro());
        }

        [Fact]
        public void Comando_de_girar_que_funcionou_volta_em_outro_dia()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.IgnoraUmEixoSozinho = true;
            driver.AceitasJunto = new[] { 0x12 };
            var ontem = new CameraUsb(driver);
            Assert.Equal("", ontem.Giro);
            Assert.True(ontem.OutroGiro());
            Assert.NotEqual("", ontem.Giro);

            var hoje = new CameraUsb(driver) { Giro = ontem.Giro };
            hoje.Girar(Eixo.Pan, 5);
            Assert.Equal(5, driver.Andando[Pan]);
            Assert.Equal(ontem.Giro, hoje.Giro);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("posicao")]
        [InlineData("escrito errado")]
        public void Comando_de_girar_desconhecido_vale_como_o_primeiro(string guardado)
        {
            DriverImitado driver = DriverImitado.Ptz();
            var camera = new CameraUsb(driver) { Giro = guardado };
            camera.Girar(Eixo.Pan, 5);
            Assert.Equal(5, driver.Andando[Pan]);
            Assert.Equal("", camera.Giro);
        }

        [Fact]
        public void Zoom_por_velocidade_continua_no_proprio_comando_quando_os_eixos_vao_juntos()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Camera.Remove(3);
            driver.Camera[13] = new DriverImitado.Controle { Min = 1, Max = 7 };
            driver.AceitasJunto = new[] { 0x12 };
            var camera = new CameraUsb(driver);
            Assert.True(camera.OutroGiro());
            camera.Girar(Eixo.Zoom, 4);
            Assert.Equal(4, driver.Andando[13]);
            camera.Girar(Eixo.Zoom, 0);
            Assert.Empty(driver.Andando);
        }

        [Fact]
        public void A_lente_tem_os_proprios_comandos_e_o_que_funcionou_volta_em_outro_dia()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Camera[13] = new DriverImitado.Controle { Min = 1, Max = 7 };
            driver.SoAndaCom = 0x10;
            var ontem = new CameraUsb(driver);
            Assert.Equal("", ontem.GiroDoZoom);
            int tentou = 0;
            do { Assert.True(ontem.OutroZoom()); Assert.True(++tentou < 10); ontem.Girar(Eixo.Zoom, 4); } while (!driver.Andando.ContainsKey(13));
            ontem.Girar(Eixo.Zoom, 0);
            Assert.Empty(driver.Andando);

            var hoje = new CameraUsb(driver) { GiroDoZoom = ontem.GiroDoZoom };
            hoje.Girar(Eixo.Zoom, -7);
            Assert.Equal(-7, driver.Andando[13]);
            Assert.Contains(ontem.GiroDoZoom, hoje.Detalhes());
            while (hoje.OutroZoom()) Assert.True(++tentou < 20, "não acaba nunca");
            Assert.Equal("", hoje.GiroDoZoom);
        }

        [Fact]
        public void Cada_comando_novo_e_julgado_pela_propria_parada()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.QueParam = new[] { 0x12 };
            var camera = new CameraUsb(driver);
            camera.InsistirParada();
            do Assert.True(camera.OutroGiro()); while (!camera.Giro.EndsWith(" 0x10"));
            camera.Girar(Eixo.Pan, 5);
            camera.Girar(Eixo.Pan, 0);
            Assert.Equal(5, driver.Andando[Pan]); // a parada dele não serve, e é isso que se quer descobrir
            camera.InsistirParada();
            Assert.Empty(driver.Andando);
        }

        [Fact]
        public void Insistir_na_parada_segura_tambem_quem_anda_com_os_dois_eixos_juntos()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.IgnoraUmEixoSozinho = true;
            driver.AceitasJunto = new[] { 0x10 };
            var camera = new CameraUsb(driver);
            Assert.True(camera.OutroGiro());
            camera.Girar(Eixo.Pan, 5);
            camera.Girar(Eixo.Tilt, 3);
            camera.InsistirParada();
            Assert.Empty(driver.Andando);
        }

        [Fact]
        public void A_lente_que_ignora_a_parada_para_quando_ela_vai_de_todos_os_jeitos()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Camera[13] = new DriverImitado.Controle { Min = 1, Max = 7 };
            var camera = new CameraUsb(driver);
            do Assert.True(camera.OutroZoom()); while (!camera.GiroDoZoom.EndsWith(" 0x2"));
            camera.Girar(Eixo.Zoom, 4);
            camera.Girar(Eixo.Zoom, 0);
            Assert.Equal(4, driver.Andando[13]);
            camera.PararLente();
            Assert.Empty(driver.Andando);
        }

        [Fact]
        public void O_relatorio_conta_quanto_a_camera_demora_para_aceitar_cada_posicao()
        {
            var camera = new CameraUsb(DriverImitado.Ptz());
            Assert.DoesNotContain("Ordens de posição", camera.Detalhes());
            camera.Apontar(Eixo.Pan, 10); camera.Apontar(Eixo.Pan, 12);
            Assert.Contains("Ordens de posição: 2, em média", camera.Detalhes());
        }

        [Theory]
        [InlineData(1, 24, 24, 24, 24)]
        [InlineData(1, 24, 24, 1, 1)]
        [InlineData(5, 20, 16, 1, 5)]     // a câmera só anda a partir da velocidade 5
        [InlineData(5, 20, 16, 16, 20)]
        [InlineData(-24, 24, 24, 3, 3)]   // driver que informa a faixa com sinal
        [InlineData(1, 1, 1, 1, 1)]
        public void Nivel_de_velocidade_vira_o_valor_do_driver(int min, int max, int niveis, int nivel, int esperado)
        {
            DriverImitado driver = DriverImitado.Ptz(min, max);
            var camera = new CameraUsb(driver);
            Assert.Equal(niveis, camera.Recursos.VelocidadePan);
            camera.Girar(Eixo.Pan, -nivel);
            Assert.Equal(-esperado, driver.Andando[Pan]);
        }

        [Fact]
        public void Mostra_so_o_que_a_camera_tem()
        {
            DriverImitado driver = DriverImitado.Ptz();
            driver.Camera.Remove(10);
            driver.Camera.Remove(11);
            driver.Camera[1] = new DriverImitado.Controle { Min = 0, Max = 0 };
            Recursos r = new CameraUsb(driver).Recursos;
            Assert.Equal(0, r.VelocidadePan);
            Assert.Equal(new[] { -170, 170 }, new[] { r.Pan.Min, r.Pan.Max });
            Assert.Null(r.Tilt);
            Assert.True(r.FocoAutomatico);
            Assert.NotNull(r.Contraluz);
            Assert.Null(r.Saturacao);
            Assert.False(r.Seguir || r.Menu || r.Dormir || r.Recalibrar || r.PresetsNaCamera);
        }

        [Fact]
        public void Foco_automatico_liga_e_desliga_sem_perder_a_distancia()
        {
            DriverImitado driver = DriverImitado.Ptz();
            var camera = new CameraUsb(driver);
            Assert.True(camera.LerFocoAutomatico());
            camera.FocoAutomatico(false);
            Assert.False(camera.LerFocoAutomatico());
            Assert.Equal(40, driver.Camera[6].Valor);
            camera.FocoAutomatico(true);
            Assert.True(camera.LerFocoAutomatico());
        }

        [Fact]
        public void Escolher_uma_distancia_de_foco_desliga_o_automatico()
        {
            DriverImitado driver = DriverImitado.Ptz();
            var camera = new CameraUsb(driver);
            camera.Apontar(Eixo.Foco, 90);
            Assert.False(camera.LerFocoAutomatico());
            Assert.Equal(90, camera.Ler(Eixo.Foco));
        }

        [Fact]
        public void Camera_desligada_vira_erro_claro_e_deixa_de_estar_viva()
        {
            DriverImitado driver = DriverImitado.Ptz();
            var camera = new CameraUsb(driver);
            Assert.True(camera.Viva());
            driver.Desligada = true;
            var erro = Assert.Throws<CameraException>(() => camera.Apontar(Eixo.Zoom, 300));
            Assert.Contains("0x80070490", erro.Message);
            Assert.False(camera.Viva());
        }

        [Theory]
        [InlineData(true)]  // webcam comum: só ajustes de imagem
        [InlineData(false)] // PTZ que anda por velocidade e não conta onde está
        public void Camera_que_nao_conta_onde_esta_continua_viva_enquanto_estiver_no_cabo(bool webcam)
        {
            DriverImitado driver = DriverImitado.Ptz();
            foreach (int id in webcam ? new[] { 0, 1, 3, 6, 10, 11 } : new[] { 0, 1, 3, 6 }) driver.Camera.Remove(id);
            if (!webcam) driver.Imagem.Clear();
            var camera = new CameraUsb(driver);
            for (int i = 0; i < 10; i++) Assert.True(camera.Viva(), "caiu na vez " + i);
            driver.Desligada = true;
            Assert.False(camera.Viva());
        }

        [Fact]
        public void Cabo_recolocado_depressa_em_camera_que_nao_conta_nada_pede_conexao_nova()
        {
            DriverImitado driver = DriverImitado.Ptz();
            foreach (int id in new[] { 0, 1, 3, 6 }) driver.Camera.Remove(id);
            driver.Imagem.Clear();
            var camera = new CameraUsb(driver);
            Assert.True(camera.Viva());
            driver.Camera.Clear(); // ela já voltou para a lista do Windows, mas a conexão antiga não serve mais
            Assert.Equal(new[] { true, true, false }, new[] { camera.Viva(), camera.Viva(), camera.Viva() });
        }

        [Fact]
        public void Camera_que_respondia_e_se_calou_no_cabo_cai_depois_de_tres_falhas()
        {
            DriverImitado driver = DriverImitado.Ptz();
            var camera = new CameraUsb(driver);
            driver.Camera.Clear();
            driver.Imagem.Clear();
            Assert.Equal(new[] { true, true, false }, new[] { camera.Viva(), camera.Viva(), camera.Viva() });
        }

        [Theory]
        [InlineData(@"\\?\usb#vid_322e&pid_2103&mi_00#6&1a2b3c&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global", "usb-322e-2103", true)]
        [InlineData(@"\\?\USB#VID_0C45&PID_6366&MI_00#7&9f&0&0000#{65e8773d}\global", "usb-0c45-6366", true)]
        [InlineData("", "", false)]
        [InlineData("@device:sw:{860BB310-5D01-11D0-BD3B-00A0C911CE86}\\{A3FCE0F5-3493-419F-958A-ABA1250EC20B}", "", false)]
        public void Reconhece_o_modelo_pelo_caminho_e_ignora_camera_virtual(string caminho, string chave, bool fisica)
        {
            var info = new DispositivoVideo { Nome = "x", Caminho = caminho };
            Assert.Equal(chave, info.Chave);
            Assert.Equal(fisica, info.Fisica);
        }
    }
}
