using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ControlePTZ.Motor;
using ControlePTZ.Motor.Usb;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>O OBS visto pela central: recebe as ordens, demora um pouco e segura a imagem da live.</summary>
    internal sealed class ObsDeMentira : IObs
    {
        private readonly Queue<KeyValuePair<long, Action>> _ordens = new Queue<KeyValuePair<long, Action>>();

        public Central Central;
        public Func<long> Agora;
        public int Demora = 20;
        public bool Responde = true, Aceita = true;

        /// <summary>O que a live mostra agora é um quadro parado.</summary>
        public bool Parada { get; private set; }
        public string[] Presas = new string[0];
        public int Seguradas;
        public string Senha;
        public int Porta;
        public bool Desligado = true;

        public CenaObs[] Cenas = { Cena("LOUVOR", "PTZ", "Faixa"), Cena("PREGADOR", "PTZ"), Cena("Celular", "Iriun"), Cena("Letra", "Texto") };
        public string NoAr = "LOUVOR";
        /// <summary>Quanto demora a transição que a equipe usa.</summary>
        public int Transicao;
        /// <summary>As cenas por onde a live passou.</summary>
        public readonly List<string> Passou = new List<string>();
        private string _antes;

        /// <summary>Quem assiste vê a câmera, e andando.</summary>
        public bool NaLive => Mostra(NoAr) && !Parada;

        public static CenaObs Cena(string nome, params string[] fontes) => new CenaObs { Nome = nome, Fontes = fontes };
        private bool Existe(string cena) => Cenas.Any(c => c.Nome == cena);
        private bool Mostra(string cena) => Cenas.Any(c => c.Nome == cena && c.Fontes.Intersect(Fontes.Select(f => f.Nome)).Contains("PTZ"));

        public void Contar() => Central.MudouOObs(new EstadoObs { Ligado = true, Fontes = Fontes, Cenas = Cenas, NoAr = NoAr });

        public void Trocar(string cena)
        {
            if (!Existe(cena) || cena == NoAr) return;
            NoAr = cena;
            Passou.Add(cena);
            Contar();
        }

        public FonteObs[] Fontes = { Fonte("PTZ", "PTZ da igreja", "1111", "2222") };

        public static FonteObs Fonte(string nome, string camera, string fabricante, string modelo, string porta = "7&1") => new FonteObs
        {
            Nome = nome,
            Aparelho = new DispositivoVideo { Nome = camera, Caminho = $@"\\?\usb#vid_{fabricante}&pid_{modelo}&mi_00#{porta}#{{65e8773d-8f56-11d0-a3b9-00a0c9223196}}\global" }
        };

        public void Ligar(string senha, int porta)
        {
            Senha = senha;
            Porta = porta;
            Desligado = false;
            Depois(Contar);
        }

        public void Desligar()
        {
            Desligado = true;
            Depois(() => { Parada = false; Central.MudouOObs(new EstadoObs()); });
        }

        public void Esconder(Troca troca) => Depois(() =>
        {
            Presas = troca.Fontes;
            if (!Aceita) { Central.Escondeu(RespostaObs.Nao); return; }
            Seguradas++;
            bool pedida = Existe(troca.Alvo) && !Mostra(troca.Alvo), cobre = !pedida && Mostra(NoAr) && Existe(troca.Cobertura) && !Mostra(troca.Cobertura);
            if (!pedida && !cobre) { Parada = Mostra(NoAr); Central.Escondeu(RespostaObs.Sim); return; }
            if (cobre) _antes = NoAr;
            Central.Escondeu(RespostaObs.Esperando);
            Depois(() => { Trocar(pedida ? troca.Alvo : troca.Cobertura); Central.Escondeu(RespostaObs.Sim); }, Transicao);
        });

        public void Revelar(string alvo) => Depois(() => { Parada = false; Trocar(Existe(alvo) ? alvo : _antes); _antes = null; });
        public void Mostrar(string cena) => Depois(() => Trocar(cena));
        /// <summary>Cada vez que pediram para abrir o OBS, e se foi a pessoa.</summary>
        public readonly List<bool> Aberturas = new List<bool>();
        public void Abrir(bool pediram) => Aberturas.Add(pediram);

        /// <summary>As fotos pedidas: quando, de qual tecla e se a câmera estava à vista, andando.</summary>
        public readonly List<(long Hora, string Nome, bool NaLive)> Fotos = new List<(long, string, bool)>();
        public void Fotografar(string fonte, string nome) => Depois(() =>
        {
            Fotos.Add((Agora(), nome, NaLive));
            Central.Fotografou(nome, System.Text.Encoding.UTF8.GetBytes($"{fonte} {Fotos.Count}"));
        });

        private void Depois(Action faz, int? demora = null) => _ordens.Enqueue(new KeyValuePair<long, Action>(Agora() + (demora ?? Demora), faz));

        public void Passo() { while (Responde && _ordens.Count > 0 && Agora() >= _ordens.Peek().Key) _ordens.Dequeue().Value(); }
    }

    /// <summary>A live no ar, com o OBS ligado, a cena 1 no começo e a cena 4 longe dela.</summary>
    internal sealed class Culto : IDisposable
    {
        public readonly ObsDeMentira Obs = new ObsDeMentira();
        public readonly Aplicativo A;
        public ICamera Real;
        /// <summary>Milissegundos em que a câmera andou à vista de quem assiste, e em que ela ficou escondida.</summary>
        public int AndouNoAr, FicouEscondida;
        /// <summary>Quanto tempo a câmera já estava quieta quando voltou a aparecer.</summary>
        public long QuietaAoSoltar = -1;
        private int[] _antes;
        private long _mexeuEm;
        private bool _estavaEscondida;

        public Culto(Func<ICamera, Func<long>, ICamera> monta = null, bool ligar = true)
        {
            A = new Aplicativo(monta: (c, t) => { Real = c; return monta == null ? c : monta(c, t); }, obs: Obs);
            if (ligar) A.Tela("obsLigar", x => { x.V = "segredo"; x.N = 4455; });
            A.Esperar(100);
            A.Grave(1);
            A.Tela("velocidade", x => x.N = 2);
            A.Toque(Tecla.Direita, 1500); A.Toque(Tecla.Mais, 600); A.Esperar(1500);
            A.Grave(4); A.Esperar(500);
            A.Toque(Tecla.N1); A.Esperar(6000);
            Assert.Equal(new[] { 0, 100 }, new[] { Real.Ler(Eixo.Pan).Value, Real.Ler(Eixo.Zoom).Value });
            A.CadaPasso = Olhar;
            Obs.Seguradas = 0;
            Obs.Passou.Clear();
            Obs.Fotos.Clear();
        }

        private void Olhar()
        {
            int[] agora = { Real.Ler(Eixo.Pan).Value, Real.Ler(Eixo.Tilt).Value, Real.Ler(Eixo.Zoom).Value };
            if (_antes != null && !agora.SequenceEqual(_antes)) { _mexeuEm = A.Agora; if (Obs.NaLive) AndouNoAr += 10; }
            if (!Obs.NaLive) FicouEscondida += 10;
            else if (_estavaEscondida) QuietaAoSoltar = A.Agora - _mexeuEm;
            _estavaEscondida = !Obs.NaLive;
            _antes = agora;
        }

        /// <summary>Escolhe, no editor, a cena da live que uma tecla pede.</summary>
        public Culto Junte(int n, string cena)
        {
            A.Tela("editar"); A.Toque(Tecla.N0 + n); A.Tela("cenaObs", x => x.V = cena); A.Tela("editar");
            return this;
        }

        /// <summary>Com que a live cobre o giro: "parada", "giro" ou o nome de uma cena.</summary>
        public Culto Cubra(string com)
        {
            bool cena = com != "parada" && com != "giro";
            A.Tela("obsGiro", x => x.V = cena ? "cena" : com);
            if (cena) A.Tela("obsCobertura", x => x.V = com);
            return this;
        }

        public void Dispose() => A.Dispose();
    }

    public class ObsTestes
    {
        [Theory]
        [InlineData(20)]
        [InlineData(250)]
        public void A_live_fica_na_imagem_de_agora_ate_a_camera_chegar_na_outra_cena(int demoraDoObs)
        {
            using (var c = new Culto())
            {
                c.Obs.Demora = demoraDoObs;
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.True(c.Obs.Parada);
                Assert.Equal("Indo para Ceia, com a imagem parada…", c.A.Mensagem);
                Assert.True(c.A.Tela().Obs.Parada);
                c.A.Esperar(7000);

                Assert.Equal(0, c.AndouNoAr);
                Assert.False(c.Obs.Parada);
                Assert.Equal(new[] { "PTZ" }, c.Obs.Presas);
                Assert.InRange(c.QuietaAoSoltar, 400, 1100);
                Assert.Equal("Em Ceia", c.A.Mensagem);
                Assert.True(c.A.Pan > 40);
            }
        }

        [Theory]
        [InlineData(Tecla.Virgula)]
        [InlineData(Tecla.Enter)]
        public void Voltar_e_centro_tambem_seguram_a_imagem(Tecla tecla)
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                c.A.Toque(tecla, 900); c.A.Esperar(7000);
                Assert.Equal(2, c.Obs.Seguradas);
                Assert.Equal(0, c.AndouNoAr);
                Assert.Equal(0, c.A.Pan);
                Assert.False(c.Obs.Parada);
            }
        }

        [Fact]
        public void Se_o_obs_nao_responde_a_camera_vai_assim_mesmo()
        {
            using (var c = new Culto())
            {
                c.Obs.Responde = false;
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.N4); c.A.Esperar(500);
                Assert.Single(c.A.Pedidos, p => p.Tipo == "ir");
                Assert.Contains("o OBS não segurou a imagem", c.A.Mensagem);

                c.Obs.Responde = true; // acordou tarde, com a câmera já no caminho: não pode ficar preso
                c.A.Esperar(200);
                Assert.False(c.Obs.Parada);
                c.A.Esperar(6000);
                Assert.Equal("Em Ceia", c.A.Mensagem);
            }
        }

        [Fact]
        public void Se_o_obs_recusa_a_camera_vai_na_hora()
        {
            using (var c = new Culto())
            {
                c.Obs.Aceita = false;
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.N4); c.A.Esperar(20);
                Assert.Single(c.A.Pedidos, p => p.Tipo == "ir");
                Assert.Contains("o OBS não segurou a imagem", c.A.Mensagem);
            }
        }

        [Theory]
        [InlineData("seta")]
        [InlineData("zoom")]
        [InlineData("roda")]
        [InlineData("bolinha")]
        public void Quem_pega_a_camera_na_mao_ve_a_imagem_ao_vivo_na_hora(string como)
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.True(c.Obs.Parada);
                if (como == "seta") c.A.Desce(Tecla.Esquerda);
                if (como == "zoom") c.A.Desce(Tecla.Menos);
                if (como == "roda") c.A.Tela("scroll", x => x.N = -1);
                if (como == "bolinha") c.A.Tela("joystick", x => x.X = -1);
                c.A.Esperar(40);
                Assert.False(c.Obs.Parada);
            }
        }

        [Fact]
        public void Mexer_na_mao_antes_de_a_imagem_parar_desiste_da_cena()
        {
            using (var c = new Culto())
            {
                c.Obs.Demora = 300;
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.N4, 20);
                c.A.Toque(Tecla.Esquerda, 200); c.A.Esperar(1500);
                Assert.DoesNotContain(c.A.Pedidos, p => p.Tipo == "ir");
                Assert.False(c.Obs.Parada);
            }
        }

        [Fact]
        public void Trocar_de_ideia_no_caminho_segura_ate_a_ultima_cena()
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(700);
                c.A.Toque(Tecla.N1); c.A.Esperar(7000);
                Assert.Equal(1, c.Obs.Seguradas);
                Assert.Equal(0, c.AndouNoAr);
                Assert.Equal(0, c.A.Pan);
                Assert.False(c.Obs.Parada);
            }
        }

        [Fact]
        public void Apertar_outra_cena_logo_que_chega_nao_mostra_o_caminho()
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.N4);
                for (int i = 0; i < 700 && c.A.Mensagem != "Em Ceia"; i++) c.A.Esperar(10);
                c.A.Toque(Tecla.N1); c.A.Esperar(7000);
                Assert.Equal(0, c.AndouNoAr);
                Assert.Equal(0, c.A.Pan);
                Assert.False(c.Obs.Parada);
            }
        }

        /// <summary>Diz que já está no destino assim que recebe a ordem, e ainda vai girar até lá.</summary>
        private sealed class DizQueJaChegou : Gravadora
        {
            private readonly Dictionary<Eixo, int> _pedido = new Dictionary<Eixo, int>();
            public DizQueJaChegou(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
            public override void Apontar(Eixo eixo, int valor) { _pedido[eixo] = valor; base.Apontar(eixo, valor); }
            public override void Girar(Eixo eixo, int velocidade) { _pedido.Remove(eixo); base.Girar(eixo, velocidade); }
            public override int? Ler(Eixo eixo) => _pedido.TryGetValue(eixo, out int v) ? v : base.Ler(eixo);
        }

        [Fact]
        public void Camera_que_diz_que_chegou_antes_da_hora_nao_aparece_girando()
        {
            using (var c = new Culto((real, agora) => new DizQueJaChegou(real, agora)))
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(7000);
                Assert.Equal(1, c.Obs.Seguradas);
                Assert.Equal(0, c.AndouNoAr);
                Assert.False(c.Obs.Parada);
            }
        }

        /// <summary>Emperra no meio do caminho e nunca chega.</summary>
        private sealed class Emperrada : Gravadora
        {
            public Emperrada(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
            public bool Presa;
            public override void Apontar(Eixo eixo, int valor) { if (!Presa) base.Apontar(eixo, valor); }
        }

        [Fact]
        public void A_imagem_nunca_fica_parada_por_mais_de_seis_segundos()
        {
            Emperrada emperrada = null;
            using (var c = new Culto((real, agora) => emperrada = new Emperrada(real, agora)))
            {
                emperrada.Presa = true;
                c.A.Toque(Tecla.N4); c.A.Esperar(12000);
                Assert.False(c.Obs.Parada);
                Assert.InRange(c.FicouEscondida, 1000, 6100);
            }
        }

        [Fact]
        public void Voltar_sem_ter_de_onde_nao_deixa_a_imagem_parada()
        {
            using (var c = new Culto())
            {
                c.A.TrocarMotor(); c.A.Esperar(1000); // motor novo não lembra das posições anteriores
                c.A.Toque(Tecla.Virgula); c.A.Esperar(1500);
                Assert.Equal("Não há posição anterior.", c.A.Mensagem);
                Assert.False(c.Obs.Parada);
            }
        }

        [Theory]
        [InlineData("cabo")]
        [InlineData("motor")]
        [InlineData("teste")]
        [InlineData("fechar")]
        [InlineData("desligar")]
        public void O_que_interrompe_a_viagem_devolve_a_imagem(string oQue)
        {
            using (var c = new Culto())
            {
                c.A.Toque(Tecla.N4); c.A.Esperar(300);
                Assert.True(c.Obs.Parada);
                if (oQue == "cabo") c.A.Tomadas.Aparelhos[0].Ligado = false;
                if (oQue == "motor") c.A.TrocarMotor();
                if (oQue == "teste") c.A.Tela("testar");
                if (oQue == "fechar") c.A.Central.Encerrar();
                if (oQue == "desligar") c.Cubra("giro");
                c.A.Esperar(oQue == "cabo" ? 1500 : 100);
                Assert.False(c.Obs.Parada);
            }
        }

        [Fact]
        public void Desligado_no_painel_a_camera_vai_direto_e_isso_fica_guardado()
        {
            using (var c = new Culto())
            {
                Assert.Equal("parada", c.A.Tela().Obs.Giro);
                c.Cubra("giro");
                Assert.Equal("giro", c.A.Tela().Obs.Giro);
                c.A.Toque(Tecla.N4);
                Assert.Equal("Indo para Ceia…", c.A.Mensagem);
                c.A.Esperar(6000);
                Assert.Equal(0, c.Obs.Seguradas);
                c.A.Abrir();
                Assert.Equal("giro", c.A.Tela().Obs.Giro);
            }
        }

        [Fact]
        public void Sem_configurar_o_obs_nada_muda()
        {
            using (var c = new Culto(ligar: false))
            {
                Assert.True(c.Obs.Desligado);
                Assert.False(c.A.Tela().Obs.Configurado);
                c.A.Toque(Tecla.N4); c.A.Esperar(40);
                Assert.Equal("Indo para Ceia…", c.A.Mensagem);
                Assert.Equal(0, c.Obs.Seguradas);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void A_espera_depois_de_chegar_e_escolhida_no_painel(int folga)
        {
            using (var c = new Culto())
            {
                Assert.Equal(1, c.A.Tela().Obs.Folga);
                c.A.Tela("obsFolga", x => x.N = folga);
                Assert.Equal(folga, c.A.Tela().Obs.Folga);
                c.A.Toque(Tecla.N4); c.A.Esperar(8000);
                int minimo = new[] { 200, 500, 1200 }[folga];
                Assert.InRange(c.QuietaAoSoltar, minimo - 60, minimo + 600);
            }
        }

        [Fact]
        public void Experimentar_segura_a_imagem_por_dois_segundos_sem_mexer_a_camera()
        {
            using (var c = new Culto())
            {
                c.A.Pedidos.Clear();
                c.A.Tela("obsTestar"); c.A.Esperar(200);
                Assert.True(c.Obs.Parada);
                Assert.Contains("Imagem parada por 2 segundos", c.A.Mensagem);
                c.A.Esperar(3000);
                Assert.False(c.Obs.Parada);
                Assert.InRange(c.FicouEscondida, 1800, 2300);
                Assert.Equal("A imagem voltou ao vivo", c.A.Mensagem);
                Assert.Empty(c.A.Pedidos);
            }
        }

        [Fact]
        public void Com_mais_de_uma_camera_no_obs_segura_a_que_o_programa_controla()
        {
            using (var c = new Culto())
            {
                string[] Usadas(params FonteObs[] fontes)
                {
                    c.A.Central.MudouOObs(new EstadoObs { Ligado = true, Fontes = fontes });
                    return c.A.Tela().Obs.Usadas;
                }
                FonteObs celular = ObsDeMentira.Fonte("Celular", "Iriun", "aaaa", "bbbb"), ptz = ObsDeMentira.Fonte("Câmera", "USB Camera", "1111", "2222");
                FonteObs mesmoNome = ObsDeMentira.Fonte("Palco", "PTZ da igreja", "cccc", "dddd"), outra = ObsDeMentira.Fonte("Porta", "Logi", "eeee", "ffff");
                var desligada = new FonteObs { Nome = "Antiga", Aparelho = new DispositivoVideo() };

                Assert.Equal(new[] { "Câmera" }, Usadas(celular, ptz, mesmoNome));       // o mesmo aparelho
                Assert.Equal(new[] { "Palco" }, Usadas(celular, mesmoNome, outra));      // o mesmo nome
                Assert.Equal(new[] { "Celular" }, Usadas(celular));                      // só há uma
                Assert.Empty(Usadas(celular, outra));                                    // não dá para saber: a pessoa escolhe
                Assert.Equal(new[] { "Antiga", "Celular", "Porta" }, Nomes(Usadas, c, desligada, celular, outra));

                c.A.Tela("obsFonte", x => x.V = "Porta");
                Assert.Equal(new[] { "Porta" }, c.A.Tela().Obs.Usadas);
                Assert.Equal(new[] { "Câmera" }, Usadas(celular, ptz));                  // a escolhida sumiu do OBS
                Assert.Equal(new[] { "Porta" }, Usadas(celular, ptz, outra));            // e voltou
                c.A.Tela("obsFonte", x => x.V = "Câmera");
                Assert.Equal(new[] { "Câmera" }, Usadas(outra, celular, ptz));
                c.A.Tela("obsFonte", x => x.V = "Não existe");
                Assert.Equal(new[] { "Câmera" }, c.A.Tela().Obs.Usadas);
            }
        }

        private static string[] Nomes(Func<FonteObs[], string[]> usadas, Culto c, params FonteObs[] fontes)
        {
            usadas(fontes);
            return c.A.Tela().Obs.Fontes.OrderBy(n => n).ToArray();
        }

        [Fact]
        public void Duas_cameras_iguais_sao_separadas_pela_porta_usb()
        {
            using (var c = new Culto())
            {
                FonteObs esquerda = ObsDeMentira.Fonte("Esquerda", "PTZ da igreja", "1111", "2222", "7&1"), direita = ObsDeMentira.Fonte("Direita", "PTZ da igreja", "1111", "2222", "9&9");
                c.A.Central.MudouOObs(new EstadoObs { Ligado = true, Fontes = new[] { esquerda, direita } });
                Assert.Equal(new[] { "Esquerda", "Direita" }, c.A.Tela().Obs.Usadas); // sem saber a porta, as duas
                EstadoCamera aberta = c.A.Tela().Camera;
                aberta.Id = "usb:" + direita.Aparelho.Caminho.ToUpperInvariant();
                c.A.Central.Receber(new Evento { Tipo = "estado", Estado = aberta });
                Assert.Equal(new[] { "Direita" }, c.A.Tela().Obs.Usadas);
            }
        }

        [Fact]
        public void A_senha_vai_cifrada_para_o_disco_e_volta_na_proxima_abertura()
        {
            using (var pasta = new PastaTemporaria())
            {
                var obs = new ObsDeMentira();
                using (var a = new Aplicativo(pasta, obs: obs))
                {
                    Assert.True(obs.Desligado);
                    a.Tela("obsLigar", x => { x.V = " palavra-secreta "; x.N = 0; }); a.Esperar(300);
                    Assert.Equal(new object[] { "palavra-secreta", 4455 }, new object[] { obs.Senha, obs.Porta });
                    Assert.True(a.Tela().Obs.Configurado && a.Tela().Obs.Ligado);
                }
                foreach (string arquivo in Directory.GetFiles(pasta.Caminho, "*", SearchOption.AllDirectories))
                    Assert.DoesNotContain("palavra-secreta", File.ReadAllText(arquivo));

                var depois = new ObsDeMentira();
                using (var a = new Aplicativo(pasta, obs: depois))
                {
                    Assert.Equal(new object[] { "palavra-secreta", 4455 }, new object[] { depois.Senha, depois.Porta });
                    a.Tela("obsDesligar"); a.Esperar(300);
                    Assert.True(depois.Desligado);
                    Assert.False(a.Tela().Obs.Configurado);
                }
                var fim = new ObsDeMentira();
                using (var a = new Aplicativo(pasta, obs: fim)) Assert.True(fim.Desligado);
            }
        }

        [Fact]
        public void Quando_o_obs_volta_o_recado_de_que_ele_nao_respondeu_sai_da_tela()
        {
            using (var c = new Culto())
            {
                c.A.Tela("obsLigar", x => x.V = "segredo");
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                Assert.Equal("O OBS não respondeu", c.A.Mensagem);
                c.Obs.Contar();
                Assert.Equal("OBS ligado", c.A.Mensagem);
                c.A.Toque(Tecla.N4); c.A.Esperar(100);
                string indo = c.A.Mensagem;
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                c.Obs.Contar();
                Assert.Equal(indo, c.A.Mensagem); // no meio do culto, a queda e a volta não tomam o lugar do que importa
            }
        }

        [Fact]
        public void O_problema_do_obs_aparece_no_painel()
        {
            using (var c = new Culto())
            {
                c.A.Central.MudouOObs(new EstadoObs { Problema = "senha" });
                Assert.Equal("senha", c.A.Tela().Obs.Problema);
                Assert.False(c.A.Tela().Obs.Ligado);
                c.A.Toque(Tecla.N4); c.A.Esperar(40);
                Assert.Equal("Indo para Ceia…", c.A.Mensagem); // sem ligação, a cena não espera ninguém
            }
        }
    }
}
