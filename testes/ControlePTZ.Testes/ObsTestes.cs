using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ControlePTZ.Motor;
using ControlePTZ.Motor.Usb;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>O OBS visto pela central: conta as câmeras que tem e devolve a imagem de uma delas depois de um tempo.</summary>
    internal sealed class ObsDeMentira : IObs
    {
        private readonly Queue<KeyValuePair<long, Action>> _ordens = new Queue<KeyValuePair<long, Action>>();

        public Aplicativo A;
        public int Demora = 20;
        public string Senha;
        public int Porta;
        public bool Desligado = true;
        /// <summary>De qual câmera do OBS foi cada imagem pedida.</summary>
        public readonly List<string> Pedidas = new List<string>();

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
            Depois(() => A.Central.MudouOObs(new EstadoObs { Ligado = true, Fontes = Fontes }));
        }

        public void Desligar()
        {
            Desligado = true;
            Depois(() => A.Central.MudouOObs(new EstadoObs()));
        }

        public void Fotografar(string fonte, string nome)
        {
            Pedidas.Add(fonte);
            Depois(() => A.Central.Fotografou(nome, Encoding.UTF8.GetBytes(A.Onde)));
        }

        private void Depois(Action faz) => _ordens.Enqueue(new KeyValuePair<long, Action>(A.Agora + Demora, faz));

        public void Passo() { while (_ordens.Count > 0 && A.Agora >= _ordens.Peek().Key) _ordens.Dequeue().Value(); }
    }

    /// <summary>A ligação com o OBS, que só serve para copiar a imagem da câmera.</summary>
    public class ObsTestes
    {
        private static EstadoObs Ligado(params FonteObs[] fontes) => new EstadoObs { Ligado = true, Fontes = fontes };

        [Fact]
        public void Com_mais_de_uma_camera_no_obs_usa_a_que_o_programa_controla()
        {
            using (var c = new Culto())
            {
                string Usada(params FonteObs[] fontes)
                {
                    c.A.Central.MudouOObs(Ligado(fontes));
                    return c.A.Tela().Obs.Usada;
                }
                FonteObs celular = ObsDeMentira.Fonte("Celular", "Iriun", "aaaa", "bbbb"), ptz = ObsDeMentira.Fonte("Câmera", "USB Camera", "1111", "2222");
                FonteObs mesmoNome = ObsDeMentira.Fonte("Palco", "PTZ da igreja", "cccc", "dddd"), outra = ObsDeMentira.Fonte("Porta", "Logi", "eeee", "ffff");
                var desligada = new FonteObs { Nome = "Antiga", Aparelho = new DispositivoVideo() };

                Assert.Equal("Câmera", Usada(celular, ptz, mesmoNome));  // o mesmo aparelho
                Assert.Equal("Palco", Usada(celular, mesmoNome, outra)); // o mesmo nome
                Assert.Equal("Celular", Usada(celular));                 // só há uma
                Assert.Null(Usada(celular, outra));                      // não dá para saber: a pessoa escolhe
                Assert.Null(Usada(desligada, celular, outra));
                Assert.Equal(new[] { "Antiga", "Celular", "Porta" }, c.A.Tela().Obs.Fontes);

                c.A.Tela("obsFonte", x => x.V = "Porta");
                Assert.Equal("Porta", c.A.Tela().Obs.Usada);
                c.A.Grave(2);
                Assert.Equal("Porta", c.Obs.Pedidas.Last());
                Assert.Equal("Câmera", Usada(celular, ptz));             // a escolhida sumiu do OBS
                Assert.Equal("Porta", Usada(celular, ptz, outra));       // e voltou
                c.A.Tela("obsFonte", x => x.V = "Câmera");
                Assert.Equal("Câmera", Usada(outra, celular, ptz));
                c.A.Tela("obsFonte", x => x.V = "Não existe");
                Assert.Equal("Câmera", c.A.Tela().Obs.Usada);
            }
        }

        [Fact]
        public void Duas_cameras_iguais_sao_separadas_pela_porta_usb()
        {
            using (var c = new Culto())
            {
                FonteObs esquerda = ObsDeMentira.Fonte("Esquerda", "PTZ da igreja", "1111", "2222", "7&1"), direita = ObsDeMentira.Fonte("Direita", "PTZ da igreja", "1111", "2222", "9&9");
                c.A.Central.MudouOObs(Ligado(esquerda, direita));
                Assert.Null(c.A.Tela().Obs.Usada); // sem saber a porta, a captura poderia ser da outra
                EstadoCamera aberta = c.A.Tela().Camera;
                Assert.Equal("usb:usb-1111-2222", aberta.Id); // o motor conta qual aparelho abriu
                aberta.Id = "usb:" + direita.Aparelho.Caminho.ToUpperInvariant();
                c.A.Central.Receber(new Evento { Tipo = "estado", Estado = aberta });
                Assert.Equal("Direita", c.A.Tela().Obs.Usada);
            }
        }

        [Fact]
        public void A_mesma_camera_posta_duas_vezes_no_obs_serve_do_mesmo_jeito()
        {
            using (var c = new Culto())
            {
                c.A.Central.MudouOObs(Ligado(ObsDeMentira.Fonte("Louvor", "PTZ da igreja", "1111", "2222"), ObsDeMentira.Fonte("Palavra", "PTZ da igreja", "1111", "2222")));
                Assert.Equal("Louvor", c.A.Tela().Obs.Usada);
            }
        }

        [Fact]
        public void Sem_saber_qual_e_a_camera_ninguem_pede_captura()
        {
            using (var c = new Culto())
            {
                c.A.Central.MudouOObs(Ligado(ObsDeMentira.Fonte("Celular", "Iriun", "aaaa", "bbbb"), ObsDeMentira.Fonte("Porta", "Logi", "eeee", "ffff")));
                c.A.Grave(1); c.A.Esperar(3000);
                Assert.Empty(c.Obs.Pedidas);
                Assert.Null(c.A.Numero(1).Foto);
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
                    Assert.False(a.Tela().Obs.Configurado);
                    a.Tela("obsLigar", x => { x.V = " palavra-secreta "; x.N = 0; });
                    Assert.Equal("Ligando ao OBS…", a.Mensagem);
                    a.Esperar(300);
                    Assert.Equal(new object[] { "palavra-secreta", 4455 }, new object[] { obs.Senha, obs.Porta });
                    Assert.True(a.Tela().Obs.Configurado && a.Tela().Obs.Ligado);
                    Assert.Equal("OBS ligado", a.Mensagem);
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
        public void Desconectar_do_obs_mantem_as_capturas_que_ja_existem()
        {
            using (var c = new Culto())
            {
                string antes = c.Vista(1);
                c.A.Tela("obsDesligar"); c.A.Esperar(300);
                Assert.NotNull(antes);
                Assert.Equal(antes, c.Vista(1));
            }
        }

        [Fact]
        public void Quando_o_obs_volta_o_recado_de_que_ele_nao_respondeu_sai_da_tela()
        {
            using (var c = new Culto())
            {
                void Volta() => c.A.Central.MudouOObs(Ligado(c.Obs.Fontes));
                c.A.Tela("obsLigar", x => x.V = "segredo");
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                Assert.Equal("O OBS não respondeu", c.A.Mensagem);
                Volta();
                Assert.Equal("OBS ligado", c.A.Mensagem);
                c.A.Toque(Tecla.N1); c.A.Esperar(100);
                string indo = c.A.Mensagem;
                c.A.Central.MudouOObs(new EstadoObs { Problema = "fechado" });
                Volta();
                Assert.Equal(indo, c.A.Mensagem); // no meio do culto, a queda e a volta não tomam o lugar do que importa
            }
        }

        [Fact]
        public void O_problema_do_obs_aparece_no_painel_e_a_camera_nao_espera_por_ele()
        {
            using (var c = new Culto())
            {
                c.A.Central.MudouOObs(new EstadoObs { Problema = "senha" });
                Assert.Equal("senha", c.A.Tela().Obs.Problema);
                Assert.False(c.A.Tela().Obs.Ligado);
                c.A.Pedidos.Clear();
                c.A.Toque(Tecla.N1);
                Assert.Equal("Indo para Púlpito…", c.A.Mensagem);
                Assert.Single(c.A.Pedidos, p => p.Tipo == "ir");
            }
        }
    }
}
