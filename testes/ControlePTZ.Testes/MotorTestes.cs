using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>As tomadas USB do computador: dá para ligar e desligar câmeras durante o teste.</summary>
    internal sealed class Tomadas : IFabricaCameras
    {
        public sealed class Aparelho
        {
            public CameraDisponivel Info; public Func<ICamera> Cria; public bool Ligado = true; public Ligada Aberta;
            /// <summary>Cabo de rede solto: nenhum comando dá erro e nenhum chega.</summary>
            public bool Mudo;
        }

        internal sealed class Ligada : Gravadora
        {
            private readonly Aparelho _aparelho;
            private int _silencios;
            public Ligada(Aparelho a, ICamera dentro, Func<long> agora) : base(dentro, agora) { _aparelho = a; }
            public override bool Viva() => _aparelho.Ligado && (_silencios = _aparelho.Mudo ? _silencios + 1 : 0) < 3;
            public override void Girar(Eixo eixo, int velocidade) { Exigir(); if (!_aparelho.Mudo) base.Girar(eixo, velocidade); }
            public override void Apontar(Eixo eixo, int valor) { Exigir(); if (!_aparelho.Mudo) base.Apontar(eixo, valor); }
            public override int? Ler(Eixo eixo) => _aparelho.Mudo ? null : base.Ler(eixo);
            private void Exigir() { if (!_aparelho.Ligado) throw new CameraException("sumiu"); }
        }

        private readonly Func<long> _agora;
        public readonly List<Aparelho> Aparelhos = new List<Aparelho>();
        public Tomadas(Func<long> agora) => _agora = agora;

        public Aparelho Ligar(string nome, string chave, Func<ICamera> cria)
        {
            var a = new Aparelho { Info = new CameraDisponivel { Id = "usb:" + chave, Nome = nome, Chave = chave }, Cria = cria };
            Aparelhos.Add(a);
            return a;
        }

        public IList<CameraDisponivel> Listar() => Aparelhos.Where(a => a.Ligado).Select(a => a.Info).ToList();

        public ICamera Abrir(string id)
        {
            Aparelho a = Aparelhos.FirstOrDefault(x => x.Ligado && !x.Mudo && x.Info.Id == id) ?? throw new CameraException("não achei");
            return a.Aberta = new Ligada(a, a.Cria(), _agora);
        }
    }

    internal sealed class BancadaMotor
    {
        public long Agora = 1000;
        public readonly Tomadas Tomadas;
        public readonly MotorCamera Motor;
        public readonly List<Evento> Eventos = new List<Evento>();

        public BancadaMotor(bool comPtz = true)
        {
            Tomadas = new Tomadas(() => Agora);
            if (comPtz) Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", Ptz);
            Motor = new MotorCamera(Tomadas, e => Eventos.Add(e));
        }

        public ICamera Ptz() => new CameraSimulada(() => Agora);

        /// <summary>A mesma câmera pela conexão VISCA, que tem as funções que faltam no USB.</summary>
        public ICamera PtzPorVisca() => new ComRecursos(Ptz(), () => Agora, r => r.Seguir = r.Menu = r.Dormir = r.Recalibrar = true);

        /// <summary>Webcam comum: tem imagem e nenhum motor.</summary>
        public ICamera Webcam() => new ComRecursos(new CameraSimulada(() => Agora), () => Agora, r =>
        {
            r.VelocidadePan = r.VelocidadeTilt = r.VelocidadeZoom = 0;
            r.Pan = r.Tilt = r.Zoom = r.Foco = null;
        });

        public void Pedir(string tipo, Action<Pedido> muda = null)
        {
            var p = new Pedido { Tipo = tipo };
            muda?.Invoke(p);
            Motor.Receber(p, Agora);
        }

        public void Esperar(long ms) { for (long fim = Agora + ms; Agora < fim;) { Agora += 10; Motor.Tick(Agora); } }

        public void Segurar(double x, double y, long ms)
        {
            for (long fim = Agora + ms; Agora < fim;)
            {
                if (Agora % 100 == 0) Pedir("mover", p => { p.X = x; p.Y = y; });
                Agora += 10;
                Motor.Tick(Agora);
            }
        }

        public EstadoCamera Estado => Eventos.Last(e => e.Tipo == "estado").Estado;
        public Gravadora Camera => Tomadas.Aparelhos.First(a => a.Info.Nome == "PTZ da igreja").Aberta;
        public int Pan => Camera.Ler(Eixo.Pan).Value;
        public int Tilt => Camera.Ler(Eixo.Tilt).Value;
        public int Zoom => Camera.Ler(Eixo.Zoom).Value;
        public string[] Avisos => Eventos.Where(e => e.Tipo == "aviso").Select(e => e.Texto).ToArray();
        public void Ir(string id, int pan, int tilt, int zoom) => Pedir("ir", p => { p.Id = id; p.Posicao = new Posicao { Pan = pan, Tilt = tilt, Zoom = zoom, FocoAutomatico = true }; });
    }

    public class MotorTestes
    {
        private static BancadaMotor Conectada(bool visca = false)
        {
            var b = new BancadaMotor(comPtz: !visca);
            if (visca) b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", b.PtzPorVisca);
            b.Pedir("abrir", p => p.Id = "auto");
            b.Esperar(500);
            return b;
        }

        [Fact]
        public void Escolhe_sozinho_a_camera_que_se_mexe()
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("Webcam do notebook", "usb-322e-2103", b.Webcam);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", b.Ptz);
            b.Pedir("abrir", p => p.Id = "auto");
            b.Esperar(500);
            Assert.True(b.Estado.Conectada);
            Assert.Equal("PTZ da igreja", b.Estado.Nome);
            Assert.Equal("usb-1111-2222", b.Estado.Chave);
        }

        [Fact]
        public void Entre_duas_ptz_prefere_a_ultima_usada()
        {
            var b = new BancadaMotor();
            b.Tomadas.Ligar("Outra PTZ", "usb-3333-4444", b.Ptz);
            b.Pedir("abrir", p => { p.Id = "auto"; p.Nome = "usb-3333-4444"; });
            b.Esperar(500);
            Assert.Equal("Outra PTZ", b.Estado.Nome);
        }

        [Fact]
        public void So_com_webcam_explica_por_que_nao_conectou()
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("Webcam do notebook", "usb-322e-2103", b.Webcam);
            b.Pedir("abrir", p => p.Id = "auto");
            b.Esperar(500);
            Assert.False(b.Estado.Conectada);
            Assert.Contains("Webcam do notebook", b.Estado.Problema);
        }

        [Fact]
        public void Cabo_que_sai_e_volta_reconecta_sozinho_com_o_mesmo_brilho()
        {
            BancadaMotor b = Conectada();
            for (int i = 0; i < 3; i++) b.Pedir("ajustar", p => { p.Id = "Brilho"; p.N = 1; });
            Tomadas.Aparelho usb = b.Tomadas.Aparelhos[0];
            usb.Ligado = false;
            b.Esperar(4000);
            Assert.False(b.Estado.Conectada);

            usb.Ligado = true;
            b.Esperar(4000);
            Assert.True(b.Estado.Conectada);
            Assert.Equal(10, b.Camera.LerAjuste(Ajuste.Brilho));
        }

        [Theory]
        [InlineData(Eixo.Pan)]
        [InlineData(Eixo.Zoom)]
        public void Cabo_que_volta_para_a_camera_que_ficou_andando(Eixo eixo)
        {
            var b = new BancadaMotor(comPtz: false);
            ICamera ptz = b.Ptz(); // a mesma câmera antes e depois do cabo: ela continua ligada na tomada
            Tomadas.Aparelho usb = b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new ComRecursos(ptz, () => b.Agora, r => r.Zoom = null));
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(300);
            b.Pedir("mover", p => { if (eixo == Eixo.Pan) p.X = 0.2; else p.Z = 0.2; }); b.Esperar(200);
            usb.Ligado = false; b.Esperar(1000); // a tecla foi solta, mas a parada não tinha por onde chegar
            usb.Ligado = true; b.Esperar(2500);
            Assert.True(b.Estado.Conectada);

            int parou = ptz.Ler(eixo).Value;
            Assert.NotEqual(ptz.Recursos.FaixaDe(eixo).Max, parou);
            b.Esperar(500);
            Assert.Equal(parou, ptz.Ler(eixo));
        }

        [Theory]
        [InlineData(3000, false)]
        [InlineData(8000, true)]
        public void Parada_que_se_perdeu_na_rede_vai_de_novo_quando_a_camera_volta(int fora, bool caiu)
        {
            var b = new BancadaMotor(comPtz: false);
            ICamera ptz = b.Ptz();
            Tomadas.Aparelho rede = b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new Gravadora(ptz, () => b.Agora));
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(300);
            b.Pedir("mover", p => p.X = 0.2); b.Esperar(200);
            rede.Mudo = true; b.Esperar(fora); // a tecla foi solta e a parada saiu sem erro, mas não chegou
            Assert.Equal(!caiu, b.Estado.Conectada);
            rede.Mudo = false; b.Esperar(2500);
            Assert.True(b.Estado.Conectada);

            int parou = ptz.Ler(Eixo.Pan).Value;
            Assert.InRange(parou, 1, 169);
            b.Esperar(500);
            Assert.Equal(parou, ptz.Ler(Eixo.Pan));
        }

        [Fact]
        public void Conectar_do_jeito_normal_nao_mexe_na_camera()
        {
            BancadaMotor b = Conectada(); // uma parada aqui poderia desligar o seguir pessoa que o controle remoto ligou
            b.Esperar(1000);
            Assert.Empty(b.Camera.Comandos);
        }

        [Fact]
        public void Camera_que_some_no_meio_do_movimento_nao_derruba_o_motor()
        {
            BancadaMotor b = Conectada();
            b.Segurar(1, 0, 300);
            b.Tomadas.Aparelhos[0].Ligado = false;
            b.Segurar(1, 0, 600);
            Assert.False(b.Estado.Conectada);
            b.Tomadas.Aparelhos[0].Ligado = true;
            b.Esperar(4000);
            Assert.True(b.Estado.Conectada);
        }

        [Fact]
        public void Seta_anda_e_para_quando_o_painel_se_cala()
        {
            BancadaMotor b = Conectada();
            b.Segurar(1, 0, 500);
            b.Esperar(700);
            int parou = b.Pan;
            Assert.True(parou > 5);
            b.Esperar(2000);
            Assert.Equal(parou, b.Pan);
        }

        [Fact]
        public void Vai_ao_preset_e_avisa_qual_foi()
        {
            BancadaMotor b = Conectada();
            b.Ir("3", -40, 12, 500);
            b.Esperar(5000);
            Assert.Equal(new[] { -40, 12, 500 }, new[] { b.Pan, b.Tilt, b.Zoom });
            Evento chegou = Assert.Single(b.Eventos, e => e.Tipo == "chegou");
            Assert.Equal("3", chegou.Id);
            Assert.True(chegou.Certo);
        }

        [Fact]
        public void Voltar_refaz_o_caminho_uma_posicao_por_vez()
        {
            BancadaMotor b = Conectada();
            b.Ir("1", 30, 0, 100); b.Esperar(4000);
            b.Ir("2", 60, 10, 300); b.Esperar(5000);
            b.Pedir("voltar"); b.Esperar(5000);
            Assert.Equal(new[] { 30, 0, 100 }, new[] { b.Pan, b.Tilt, b.Zoom });
            b.Pedir("voltar"); b.Esperar(5000);
            Assert.Equal(0, b.Pan);
            b.Pedir("voltar");
            Assert.Contains(b.Avisos, a => a.Contains("posição anterior"));
        }

        [Fact]
        public void Voltar_tambem_desfaz_um_empurrao_na_seta()
        {
            BancadaMotor b = Conectada();
            b.Ir("1", 30, 5, 100); b.Esperar(4000);
            b.Segurar(1, 0, 800);
            b.Pedir("parar");
            b.Esperar(1000);
            Assert.True(b.Pan > 40, $"pan {b.Pan}");
            b.Pedir("voltar"); b.Esperar(4000);
            Assert.Equal(30, b.Pan);
        }

        [Fact]
        public void Le_a_posicao_para_gravar_o_preset()
        {
            BancadaMotor b = Conectada();
            b.Ir("x", 25, -10, 400); b.Esperar(5000);
            b.Pedir("ler", p => p.Id = "gravar 5");
            Evento lida = Assert.Single(b.Eventos, e => e.Tipo == "leitura");
            Assert.Equal("gravar 5", lida.Id);
            Assert.Equal(new int?[] { 25, -10, 400 }, new[] { lida.Posicao.Pan, lida.Posicao.Tilt, lida.Posicao.Zoom });
            Assert.True(lida.Posicao.FocoAutomatico);
        }

        [Fact]
        public void Gravar_leva_a_camera_ao_valor_guardado()
        {
            BancadaMotor b = Conectada(); // ela conta graus inteiros e pode parar entre um grau e outro
            b.Segurar(0.35, 0, 400); b.Pedir("parar"); b.Esperar(1000);
            b.Camera.Comandos.Clear();
            b.Pedir("ler", p => p.Id = "gravar 5"); b.Esperar(1000);

            int? guardado = b.Eventos.Single(e => e.Tipo == "leitura").Posicao.Pan;
            Assert.Contains(b.Camera.Comandos, c => c.Tipo == "apontar" && c.Eixo == Eixo.Pan && c.Valor == guardado);
            Assert.DoesNotContain(b.Eventos, e => e.Tipo == "chegou"); // o visor continua dizendo que gravou
        }

        private static readonly Posicao ComFocoFixo = new Posicao { Pan = 10, Tilt = 0, Zoom = 800, Foco = 72, FocoAutomatico = false };

        [Fact]
        public void Com_o_foco_fixo_a_cena_volta_a_distancia_gravada_nela()
        {
            BancadaMotor b = Conectada();
            b.Pedir("foco", p => p.Liga = false);
            b.Pedir("ir", p => { p.Id = "5"; p.Posicao = ComFocoFixo; });
            b.Esperar(6000);
            Assert.False(b.Camera.LerFocoAutomatico());
            Assert.Equal(72, b.Camera.Ler(Eixo.Foco));
        }

        [Theory]
        [InlineData("ir")]
        [InlineData("voltar")]
        [InlineData("centro")]
        public void O_foco_fixo_so_volta_ao_automatico_no_botao(string caminho)
        {
            BancadaMotor b = Conectada();
            b.Ir("1", 40, 10, 500); b.Esperar(6000); // cenas gravadas com o foco automático
            b.Pedir("foco", p => p.Liga = false); b.Esperar(200);
            b.Eventos.Clear();
            if (caminho == "centro") b.Pedir("centro"); else b.Ir("2", -40, 0, 100);
            b.Esperar(6000);
            if (caminho == "voltar") { b.Pedir("voltar"); b.Esperar(6000); }

            Assert.False(b.Camera.LerFocoAutomatico());
            Assert.DoesNotContain(b.Eventos, e => e.Tipo == "estado" && e.Estado.FocoAuto != false);
        }

        [Fact]
        public void O_foco_automatico_nao_vira_fixo_por_causa_da_cena()
        {
            BancadaMotor b = Conectada();
            b.Pedir("ir", p => { p.Id = "5"; p.Posicao = ComFocoFixo; });
            b.Esperar(6000);
            Assert.True(b.Camera.LerFocoAutomatico());
            Assert.True(b.Estado.FocoAuto);
        }

        /// <summary>Volta sozinha para o foco automático toda vez que a lente mexe.</summary>
        private sealed class FocaSozinha : Gravadora
        {
            public FocaSozinha(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
            public bool NaoAceitaFixo;
            public int Fixou;
            public override void FocoAutomatico(bool ligado) { if (!ligado) Fixou++; base.FocoAutomatico(ligado || NaoAceitaFixo); }
            public override void Apontar(Eixo eixo, int valor)
            {
                base.Apontar(eixo, valor);
                if (eixo == Eixo.Zoom) base.FocoAutomatico(true);
            }
        }

        private static BancadaMotor ComQueFocaSozinha(out Func<FocaSozinha> camera, bool naoAceitaFixo = false)
        {
            var b = new BancadaMotor(comPtz: false);
            FocaSozinha atual = null;
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => atual = new FocaSozinha(b.Ptz(), () => b.Agora) { NaoAceitaFixo = naoAceitaFixo });
            b.Pedir("abrir", p => p.Id = "auto");
            b.Esperar(100);
            camera = () => atual;
            return b;
        }

        [Fact]
        public void Se_a_camera_volta_sozinha_ao_automatico_o_foco_e_fixado_de_novo()
        {
            BancadaMotor b = ComQueFocaSozinha(out Func<FocaSozinha> camera);
            b.Pedir("foco", p => p.Liga = false); b.Esperar(200);
            b.Eventos.Clear();
            for (int i = 0; i < 5; i++)
            {
                b.Pedir("zoom", p => p.N = 2);
                b.Esperar(4000);
                Assert.False(camera().LerFocoAutomatico());
            }
            Assert.DoesNotContain(b.Eventos, e => e.Tipo == "estado" && e.Estado.FocoAuto != false);
        }

        [Fact]
        public void Camera_que_nao_aceita_o_foco_fixo_nao_e_importunada()
        {
            BancadaMotor b = ComQueFocaSozinha(out Func<FocaSozinha> camera, naoAceitaFixo: true);
            b.Pedir("foco", p => p.Liga = false);
            b.Esperar(60000);
            Assert.InRange(camera().Fixou, 2, 5);
            Assert.True(b.Estado.FocoAuto); // a tela mostra o que a câmera faz
        }

        [Fact]
        public void O_foco_continua_fixo_quando_a_camera_cai_e_volta()
        {
            BancadaMotor b = ComQueFocaSozinha(out Func<FocaSozinha> camera);
            b.Pedir("foco", p => p.Liga = false); b.Esperar(200);
            Tomadas.Aparelho usb = b.Tomadas.Aparelhos.Single();
            usb.Ligado = false; b.Esperar(4000);
            usb.Ligado = true; b.Esperar(8000); // religada, ela acorda no automático
            Assert.False(camera().LerFocoAutomatico());
        }

        [Fact]
        public void Cena_gravada_com_o_foco_fixo_guarda_a_distancia()
        {
            BancadaMotor b = ComQueFocaSozinha(out _);
            b.Pedir("focoPasso", p => p.N = 1); b.Esperar(300);
            b.Pedir("zoom", p => p.N = 1);
            b.Pedir("ler", p => p.Id = "gravar 5");
            Posicao gravada = b.Eventos.Single(e => e.Tipo == "leitura").Posicao;
            Assert.False(gravada.FocoAutomatico);
            Assert.NotNull(gravada.Foco);
        }

        [Fact]
        public void Centro_aponta_para_a_frente_e_abre_a_imagem()
        {
            BancadaMotor b = Conectada();
            b.Ir("1", 80, 40, 1500); b.Esperar(6000);
            b.Pedir("centro"); b.Esperar(6000);
            Assert.Equal(new[] { 0, 0, 100 }, new[] { b.Pan, b.Tilt, b.Zoom });
        }

        [Fact]
        public void Brilho_anda_em_passos_e_para_no_limite()
        {
            BancadaMotor b = Conectada();
            for (int i = 0; i < 20; i++) b.Pedir("ajustar", p => { p.Id = "Brilho"; p.N = 1; });
            Assert.Equal(14, b.Camera.LerAjuste(Ajuste.Brilho));
            Assert.Equal(7, b.Eventos.Last(e => e.Tipo == "ajustado").N);
            b.Pedir("ajustar", p => { p.Id = "Brilho"; p.N = -1; });
            Assert.Equal(13, b.Camera.LerAjuste(Ajuste.Brilho));
        }

        [Fact]
        public void Foco_manual_anda_em_passos_e_desliga_o_automatico()
        {
            BancadaMotor b = Conectada();
            b.Pedir("focoPasso", p => p.N = 1);
            b.Esperar(500);
            Assert.False(b.Estado.FocoAuto);
            Assert.True(b.Camera.Ler(Eixo.Foco) > 50);
            b.Pedir("foco", p => p.Liga = true);
            b.Esperar(200);
            Assert.True(b.Estado.FocoAuto);
        }

        [Fact]
        public void O_que_a_camera_nao_tem_e_ignorado_sem_aviso()
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new ComRecursos(b.Ptz(), () => b.Agora, r =>
            {
                r.Foco = r.Brilho = r.Contraluz = r.Contraste = r.Saturacao = null;
                r.FocoAutomatico = false;
            }));
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(500);
            foreach (string item in new[] { "seguir", "menu", "dormir", "recalibrar", "foco", "focoAuto", "brilho", "contraluz", "imagem", "memoria" }) Assert.DoesNotContain(item, b.Estado.Tem);
            int antes = b.Camera.Comandos.Count;
            foreach (string id in new[] { "Seguir", "Menu", "Dormir", "Recalibrar" }) b.Pedir("funcao", p => { p.Id = id; p.Liga = true; });
            b.Pedir("ajustar", p => { p.Id = "Brilho"; p.N = 1; });
            b.Pedir("contraluz", p => p.Liga = true);
            b.Pedir("imagem", p => p.Id = "viva");
            b.Pedir("foco", p => p.Liga = true);
            b.Pedir("focoPasso", p => p.N = 1);
            b.Pedir("memoria", p => p.N = 1);
            b.Esperar(300);
            Assert.Empty(b.Avisos);
            Assert.Equal(antes, b.Camera.Comandos.Count);
            Assert.False(b.Estado.Seguindo || b.Estado.MenuAberto || b.Estado.Dormindo);
        }

        /// <summary>Diz que tem posição, mas a leitura falha enquanto estiver muda.</summary>
        private sealed class SemLeitura : Gravadora
        {
            public bool Muda = true;
            public SemLeitura(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
            public override int? Ler(Eixo eixo) => Muda && (eixo == Eixo.Pan || eixo == Eixo.Tilt) ? null : base.Ler(eixo);
        }

        [Fact]
        public void Cenas_so_acendem_quando_a_camera_informa_mesmo_a_posicao()
        {
            var b = new BancadaMotor(comPtz: false);
            var camera = new SemLeitura(b.Ptz(), () => b.Agora);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => camera);
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(500);
            Assert.Contains("mover", b.Estado.Tem);
            Assert.Contains("centro", b.Estado.Tem);
            Assert.DoesNotContain("presets", b.Estado.Tem);
            Assert.DoesNotContain("voltar", b.Estado.Tem);

            camera.Muda = false; b.Esperar(2500);
            Assert.Contains("presets", b.Estado.Tem);
            Assert.Contains("voltar", b.Estado.Tem);

            camera.Muda = true; b.Esperar(5000); // uma falha passageira no meio do culto não apaga as cenas
            Assert.Contains("presets", b.Estado.Tem);
        }

        [Fact]
        public void Avisa_que_pode_demorar_antes_de_chamar_o_driver()
        {
            var b = new BancadaMotor(comPtz: false);
            bool avisou = false;
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => { avisou = b.Eventos.Any(e => e.Tipo == "demora"); return b.Ptz(); });
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(100);
            Assert.True(avisou);

            b.Eventos.Clear();
            b.Pedir("listar");
            Assert.Equal(new[] { "demora", "cameras" }, b.Eventos.Select(e => e.Tipo));
        }

        [Fact]
        public void Mexer_na_camera_solta_o_seguir_pessoa()
        {
            BancadaMotor b = Conectada(visca: true);
            b.Pedir("funcao", p => { p.Id = "Seguir"; p.Liga = true; });
            b.Esperar(200);
            Assert.True(b.Estado.Seguindo);
            b.Segurar(1, 0, 300);
            Assert.False(b.Estado.Seguindo);
        }

        [Fact]
        public void Camera_parada_nao_enche_o_painel_de_mensagens()
        {
            BancadaMotor b = Conectada();
            b.Esperar(1000);
            b.Eventos.Clear();
            b.Esperar(10000);
            Assert.DoesNotContain(b.Eventos, e => e.Tipo == "estado");
            Assert.InRange(b.Eventos.Count(e => e.Tipo == "vivo"), 9, 11);
        }

        [Fact]
        public void Teste_da_camera_aprova_a_simulada_e_deixa_tudo_como_estava()
        {
            BancadaMotor b = Conectada();
            b.Ir("1", 20, 5, 200); b.Esperar(4000);
            b.Pedir("testar");
            b.Esperar(90000);
            Evento fim = b.Eventos.Last(e => e.Tipo == "teste");
            Assert.True(fim.Certo);
            Assert.DoesNotContain("[FALHOU]", fim.Texto);
            foreach (string item in new[] { "[OK] Lados", "[OK] Cima e baixo", "[OK] Parada", "[OK] Zoom", "[OK] Presets", "[OK] Foco", "[OK] Brilho" }) Assert.Contains(item, fim.Texto);
            Assert.Equal(new[] { 20, 5, 200 }, new[] { b.Pan, b.Tilt, b.Zoom });
            Assert.False(b.Estado.Testando);
        }

        /// <summary>Aceita o comando de girar e não sai do lugar, como a câmera da igreja.</summary>
        private static BancadaMotor QueIgnoraOGiro(params string[] jaSabe)
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new IgnoraOGiro(b.Ptz(), () => b.Agora));
            b.Pedir("abrir", p => { p.Id = "auto"; p.PorPosicao = jaSabe; });
            b.Esperar(500);
            return b;
        }

        private static int ToqueCurto(BancadaMotor b, int sentido)
        {
            int antes = b.Pan;
            b.Segurar(sentido, 0, 300);
            b.Pedir("parar");
            b.Esperar(1000);
            return (b.Pan - antes) * sentido;
        }

        [Fact]
        public void Camera_que_ignora_o_giro_responde_no_primeiro_toque_quando_o_painel_ja_sabe()
        {
            Assert.Equal(0, ToqueCurto(QueIgnoraOGiro(), 1)); // sem saber, o primeiro toque se perde
            Assert.InRange(ToqueCurto(QueIgnoraOGiro("usb-1111-2222"), 1), 6, 25);
            Assert.Equal(0, ToqueCurto(QueIgnoraOGiro("usb-3333-4444"), 1)); // isso vale para outra câmera
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Conta_ao_painel_como_a_camera_anda(bool ignoraOGiro)
        {
            BancadaMotor b = ignoraOGiro ? QueIgnoraOGiro() : Conectada();
            Assert.Null(b.Estado.PorPosicao);
            b.Segurar(0.5, 0, 4000);
            b.Pedir("parar");
            b.Esperar(1500);
            Assert.Equal(ignoraOGiro, b.Estado.PorPosicao);
        }

        [Fact]
        public void Cabo_que_soltou_e_voltou_nao_faz_esquecer_como_a_camera_anda()
        {
            BancadaMotor b = QueIgnoraOGiro();
            b.Segurar(0.5, 0, 4000);
            b.Pedir("parar");
            b.Esperar(1500);
            b.Tomadas.Aparelhos[0].Ligado = false;
            b.Esperar(5000);
            Assert.False(b.Estado.Conectada);
            b.Tomadas.Aparelhos[0].Ligado = true;
            b.Esperar(5000);
            Assert.True(b.Estado.Conectada);
            Assert.InRange(ToqueCurto(b, 1), 6, 25);
        }

        [Fact]
        public void Teste_da_camera_aprova_a_que_ignora_o_giro_e_anda_por_posicao()
        {
            BancadaMotor b = QueIgnoraOGiro();
            b.Pedir("testar");
            b.Esperar(90000);
            string texto = b.Eventos.Last(e => e.Tipo == "teste").Texto;
            Assert.DoesNotContain("[FALHOU]", texto);
            Assert.Contains("[OK] Lados", texto);
            Assert.Contains("[OK] Cima e baixo", texto);
            Assert.Contains("aceita o comando de girar e não sai do lugar", texto);
            Assert.Equal(new[] { 0, 0 }, new[] { b.Pan, b.Tilt });
        }

        [Fact]
        public void Teste_da_camera_chega_ao_fim_e_reprova_a_que_nao_anda_de_jeito_nenhum()
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new IgnoraOGiro(b.Ptz(), () => b.Agora) { NemPorPosicao = true });
            b.Pedir("abrir", p => p.Id = "auto");
            b.Esperar(500);
            b.Pedir("testar");
            b.Esperar(120000);
            Evento fim = b.Eventos.Last(e => e.Tipo == "teste");
            Assert.False(b.Estado.Testando);
            Assert.Contains("[FALHOU] Lados", fim.Texto);
            Assert.Contains("[FALHOU] Cima e baixo", fim.Texto);
            Assert.Contains("[OK] Zoom", fim.Texto);
            Assert.Null(b.Estado.PorPosicao);
        }

        [Fact]
        public void Teste_da_camera_reprova_presets_quando_a_posicao_nao_e_informada()
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new ComRecursos(b.Ptz(), () => b.Agora, r => { r.Pan = null; r.Tilt = null; }));
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(500);
            b.Pedir("testar");
            b.Esperar(90000);
            Assert.Contains("[FALHOU] Presets", b.Eventos.Last(e => e.Tipo == "teste").Texto);
            Assert.DoesNotContain("presets", b.Estado.Tem);
        }

        [Fact]
        public void Tocar_em_qualquer_coisa_cancela_o_teste()
        {
            BancadaMotor b = Conectada();
            b.Pedir("testar");
            b.Esperar(2000);
            Assert.True(b.Estado.Testando);
            b.Pedir("parar");
            b.Esperar(1000);
            Assert.False(b.Estado.Testando);
            int pan = b.Pan;
            b.Esperar(5000);
            Assert.Equal(pan, b.Pan);
        }

        [Fact]
        public void Gravar_no_meio_do_teste_interrompe_o_teste()
        {
            BancadaMotor b = Conectada();
            b.Pedir("testar"); b.Esperar(2000);
            b.Pedir("ler", p => p.Id = "gravar 5"); b.Esperar(200);
            Assert.False(b.Estado.Testando);
        }

        [Theory]
        [InlineData("centro")]
        [InlineData("recalibrar")]
        [InlineData("seguir")]
        public void Parada_atrasada_da_seta_nao_corta_o_que_a_camera_faz_sozinha(string pedido)
        {
            var b = new BancadaMotor(comPtz: false);
            b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new ComRecursos(b.PtzPorVisca(), () => b.Agora, r => r.PresetsNaCamera = true));
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(500);
            b.Segurar(1, 0, 1000);
            b.Pedir("parar");
            b.Esperar(50);
            if (pedido == "centro") b.Pedir("centro");
            else b.Pedir("funcao", p => { p.Id = pedido == "seguir" ? "Seguir" : "Recalibrar"; p.Liga = true; });
            int antes = b.Camera.Comandos.Count;
            b.Esperar(1500);
            Assert.DoesNotContain(b.Camera.Comandos.Skip(antes), c => c.Tipo == "girar" || c.Tipo == "insistir");
        }

        [Theory]
        [InlineData("centro")]
        [InlineData("memoria")]
        [InlineData("seguir")]
        public void Pacote_perdido_na_rede_nao_corta_o_que_a_camera_faz_sozinha(string pedido)
        {
            var b = new BancadaMotor(comPtz: false);
            Tomadas.Aparelho rede = b.Tomadas.Ligar("PTZ da igreja", "usb-1111-2222", () => new ComRecursos(b.PtzPorVisca(), () => b.Agora, r => r.PresetsNaCamera = true));
            b.Pedir("abrir", p => p.Id = "auto"); b.Esperar(500);
            b.Segurar(1, 0, 500);
            b.Pedir("parar"); b.Esperar(1000);
            if (pedido == "seguir") b.Pedir("funcao", p => { p.Id = "Seguir"; p.Liga = true; });
            else b.Pedir(pedido, p => p.N = 4);
            int antes = b.Camera.Comandos.Count;
            rede.Mudo = true; b.Esperar(2100);
            rede.Mudo = false; b.Esperar(2500);
            Assert.True(b.Estado.Conectada);
            Assert.DoesNotContain(b.Camera.Comandos.Skip(antes), c => c.Tipo == "girar" || c.Tipo == "insistir");
        }

        [Fact]
        public void Mensagens_sobrevivem_a_viagem_entre_os_dois_processos()
        {
            var ida = new Pedido { Tipo = "ir", Id = "7", X = -0.35, Posicao = new Posicao { Pan = -12, Zoom = 340, FocoAutomatico = false } };
            Pedido volta = Json.Ler<Pedido>(Json.Escrever(ida));
            Assert.Equal("ir", volta.Tipo);
            Assert.Equal(-0.35, volta.X);
            Assert.Equal(-12, volta.Posicao.Pan);
            Assert.Null(volta.Posicao.Tilt);
            Assert.False(volta.Posicao.FocoAutomatico);
            Assert.DoesNotContain("\n", Json.Escrever(new Evento { Tipo = "teste", Texto = "linha 1\nlinha 2 ação [OK]" }));
        }
    }
}
