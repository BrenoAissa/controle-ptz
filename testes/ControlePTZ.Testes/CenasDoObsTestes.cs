using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>
    /// As cenas do OBS de mentira, com as manias que o código do OBS 33 tem no Modo estúdio (OBSBasic_Transitions.cpp): uma troca pedida no
    /// meio de outra é ignorada, mas ele passa a achar que está na cena nova; e no fim de cada transição a prévia vira a cena que saiu do ar.
    /// </summary>
    internal sealed partial class ServidorObs
    {
        public sealed class Item { public string Fonte; public bool Visivel = true, Cena, Grupo; }

        private static Item[] Com(params string[] fontes) => fontes.Select(f => new Item { Fonte = f }).ToArray();

        /// <summary>De cima para baixo, como na tela do OBS.</summary>
        public string[] Ordem = { "LOUVOR", "PREGADOR", "Celular", "Letra" };
        public readonly ConcurrentDictionary<string, Item[]> Cenas = new ConcurrentDictionary<string, Item[]>
        {
            ["LOUVOR"] = Com("Câmera PTZ", "Faixa"), ["PREGADOR"] = Com("Câmera PTZ"), ["Celular"] = Com("Iriun"), ["Letra"] = Com("Texto")
        };
        public readonly ConcurrentDictionary<string, Item[]> Grupos = new ConcurrentDictionary<string, Item[]>();

        /// <summary>A cena que aparece na live, a que o OBS pensa que está no ar e a da prévia (nula fora do Modo estúdio).</summary>
        public volatile string NaTela = "LOUVOR", Programa = "LOUVOR", Previa;
        public int Transicao = 150;
        /// <summary>A câmera não está mandando imagem, e a foto dela sai toda preta: um JPEG de quase nada.</summary>
        public volatile bool Escura;
        public int Ignoradas;
        /// <summary>Por onde a live passou.</summary>
        public readonly ConcurrentQueue<string> Passou = new ConcurrentQueue<string>();
        private volatile string _indo;
        private int _vez;

        public void TrocarCena(string cena)
        {
            string volta;
            int vez;
            lock (Passou)
            {
                string ultima = Programa;
                Programa = cena;
                if (Previa != null && _indo != null) { Ignoradas++; return; }
                volta = Previa != null && ultima != Previa ? ultima : null;
                _indo = cena;
                vez = ++_vez;
            }
            Avisar("SceneTransitionStarted");
            Task.Delay(Transicao).ContinueWith(_ =>
            {
                lock (Passou)
                {
                    if (vez != _vez) return;
                    NaTela = cena;
                    _indo = null;
                    if (volta != null) Previa = volta;
                    Passou.Enqueue(cena);
                }
                Avisar("SceneTransitionEnded");
                Avisar("CurrentProgramSceneChanged", new { sceneName = cena });
            });
        }

        private bool Aparece(Item[] itens, string fonte) => itens.Any(i => i.Visivel && (i.Fonte == fonte
            || (i.Cena && Aparece(Cenas[i.Fonte], fonte)) || (i.Grupo && Aparece(Grupos[i.Fonte], fonte))));

        /// <summary>A câmera está na live, e andando: nem coberta por outra cena, nem com a imagem parada.</summary>
        public bool AoVivo
        {
            get
            {
                string indo = _indo;
                return (Aparece(Cenas[NaTela], "Câmera PTZ") || (indo != null && Aparece(Cenas[indo], "Câmera PTZ"))) && !Congelada("Câmera PTZ");
            }
        }

        private string ResponderCenas(string tipo, Func<string, string> de, out int codigo)
        {
            var js = new JavaScriptSerializer();
            string Dados(object o) => ",\"responseData\":" + js.Serialize(o);
            string Itens(Item[] itens) => Dados(new
            {
                sceneItems = itens.Select(i => new
                {
                    sourceName = i.Fonte, sceneItemEnabled = i.Visivel, sourceType = i.Cena || i.Grupo ? "OBS_SOURCE_TYPE_SCENE" : "OBS_SOURCE_TYPE_INPUT",
                    isGroup = i.Cena || i.Grupo ? i.Grupo : (bool?)null
                })
            });
            codigo = 100;
            string cena = de("sceneName"), fonte = de("sourceName");
            switch (tipo)
            {
                case "GetSceneList":
                    return Dados(new { currentProgramSceneName = Programa, currentPreviewSceneName = Previa, scenes = Ordem.Reverse().Select((n, i) => new { sceneName = n, sceneIndex = i }) });
                case "GetSceneItemList":
                    if (Cenas.TryGetValue(cena, out Item[] daCena)) return Itens(daCena);
                    break;
                case "GetGroupSceneItemList":
                    if (Grupos.TryGetValue(cena, out Item[] doGrupo)) return Itens(doGrupo);
                    break;
                case "GetCurrentSceneTransition": return Dados(new { transitionName = "Esmaecer", transitionFixed = false, transitionDuration = Transicao });
                case "GetSceneSceneTransitionOverride": return Dados(new { transitionName = (string)null, transitionDuration = (int?)null });
                case "SetCurrentProgramScene":
                    if (!Cenas.ContainsKey(cena)) break;
                    TrocarCena(cena);
                    return "";
                case "SetCurrentPreviewScene":
                    if (Previa == null) { codigo = 506; return ""; }
                    Previa = cena;
                    return "";
                case "GetSourceActive":
                    if (!Entradas.ContainsKey(fonte)) break;
                    string indo = _indo;
                    return Dados(new { videoActive = Aparece(Cenas[NaTela], fonte) || (indo != null && Aparece(Cenas[indo], fonte)), videoShowing = true });
                case "GetSourceScreenshot":
                    if (!Entradas.ContainsKey(fonte)) break;
                    return Dados(new { imageData = "data:image/jpg;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(("foto de " + fonte).PadRight(Escura ? 900 : 9000))) });
                default: codigo = 204; return "";
            }
            codigo = 600;
            return "";
        }
    }

    public sealed class CenasDoObsTestes : ComObsDeVerdade
    {
        private const string Ptz = "Câmera PTZ";

        private void LigarCom(Action<ServidorObs> muda = null)
        {
            Ligar(muda: muda);
            EsperaLigar();
        }

        private void Esconder(string cobertura = null, string alvo = null) => _cliente.Esconder(new Troca { Fontes = new[] { Ptz }, Cobertura = cobertura, Alvo = alvo });

        /// <summary>Espera a resposta final de uma ordem de esconder. Nesse momento a câmera pode andar.</summary>
        private RespostaObs Resposta()
        {
            RespostaObs r = RespostaObs.Esperando;
            Espera(() => _respostas.TryDequeue(out r) && r != RespostaObs.Esperando, "responder");
            return r;
        }

        private void EsperaNaTela(string cena) => Espera(() => _obs.NaTela == cena, "chegar em " + cena + ", ficou em " + _obs.NaTela);

        [Fact]
        public void Conta_as_cenas_e_tudo_o_que_aparece_em_cada_uma()
        {
            LigarCom(o =>
            {
                o.Ordem = new[] { "Dentro de outra", "No grupo", "Escondida", "LOUVOR" };
                o.Cenas["Dentro de outra"] = new[] { new ServidorObs.Item { Fonte = "LOUVOR", Cena = true } };
                o.Grupos["Grupo"] = new[] { new ServidorObs.Item { Fonte = Ptz } };
                o.Cenas["No grupo"] = new[] { new ServidorObs.Item { Fonte = "Grupo", Grupo = true } };
                o.Cenas["Escondida"] = new[] { new ServidorObs.Item { Fonte = Ptz, Visivel = false }, new ServidorObs.Item { Fonte = "Texto" } };
            });
            Assert.Equal(new[] { "Dentro de outra", "No grupo", "Escondida", "LOUVOR" }, Agora.Cenas.Select(c => c.Nome));
            Assert.Equal(new[] { true, true, false, true }, Agora.Cenas.Select(c => c.Fontes.Contains(Ptz)));
            Assert.Equal("LOUVOR", Agora.NoAr);

            _obs.Cenas["Escondida"] = new[] { new ServidorObs.Item { Fonte = Ptz } }; // a pessoa clicou no olhinho
            _obs.Avisar("SceneItemEnableStateChanged");
            Espera(() => Agora.Cenas[2].Fontes.Contains(Ptz), "ver a fonte aparecer");
            _obs.TrocarCena("No grupo");
            Espera(() => Agora.NoAr == "No grupo", "ver a cena do ar mudar");
        }

        [Fact]
        public void Trocar_a_colecao_de_cenas_no_obs_atualiza_a_lista()
        {
            LigarCom();
            _obs.TrocarCena("PREGADOR");
            Espera(() => Agora.NoAr == "PREGADOR", "ver a cena do ar");
            _obs.Avisar("CurrentSceneCollectionChanging");
            _obs.Carregando = true;
            _obs.Avisar("InputCreated"); // um aviso que escapou no meio não pode esvaziar a lista
            Thread.Sleep(300);
            Assert.Equal(4, Agora.Cenas.Length);
            _obs.Ordem = new[] { "Casamento" };
            _obs.Cenas["Casamento"] = new[] { new ServidorObs.Item { Fonte = Ptz } };
            _obs.NaTela = _obs.Programa = "Casamento";
            _obs.Carregando = false;
            _obs.Avisar("CurrentSceneCollectionChanged");
            Espera(() => Agora.Cenas.Length == 1, "ver a coleção nova");
            Thread.Sleep(300);
            Assert.Equal(new[] { "Casamento", "Casamento" }, new[] { Agora.Cenas[0].Nome, Agora.NoAr });
        }

        [Theory]
        [InlineData(null)]
        [InlineData("PREGADOR")] // Modo estúdio, com a cena do pregador na prévia
        public void Cobre_com_outra_cena_e_so_libera_a_camera_depois_da_transicao(string previa)
        {
            LigarCom(o => o.Previa = previa);
            Esconder("Celular");
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.Equal("Celular", _obs.NaTela);
            Assert.False(_obs.AoVivo);
            _cliente.Revelar(null);
            EsperaNaTela("LOUVOR");
            Assert.Equal(new[] { "Celular", "LOUVOR" }, _obs.Passou);
            Espera(() => _obs.Previa == previa, "devolver a prévia, ficou em " + _obs.Previa);
        }

        [Fact]
        public void Avisa_que_a_transicao_comecou_para_ninguem_desistir_no_meio()
        {
            LigarCom(o => o.Transicao = 700);
            Stopwatch t = Stopwatch.StartNew();
            Esconder("Celular");
            Espera(() => _respostas.Count == 1, "avisar que começou", 400);
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.InRange(t.ElapsedMilliseconds, 690, 1500);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Com_outra_transicao_acabando_avisa_logo_que_vai_demorar(bool nossa)
        {
            LigarCom(o => o.Transicao = 1200);
            if (nossa)
            {
                Esconder("Celular");
                Resposta();
                _cliente.Revelar(null); // a câmera chegou, e a live está voltando para ela
            }
            else _obs.TrocarCena("PREGADOR"); // a pessoa trocou no OBS
            Thread.Sleep(300);
            while (_respostas.TryDequeue(out _)) { }
            Stopwatch t = Stopwatch.StartNew();
            Esconder("Celular");
            Espera(() => !_respostas.IsEmpty, "avisar", 300); // passando de 400 ms, a câmera sairia à vista
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.Equal("Celular", _obs.NaTela);
            Assert.InRange(t.ElapsedMilliseconds, 1900, 3200);
            Assert.Equal(0, _obs.Ignoradas);
        }

        [Fact]
        public void Na_chegada_vai_para_a_cena_que_a_tecla_pede()
        {
            LigarCom();
            Esconder("Celular", "PREGADOR");
            Resposta();
            _cliente.Revelar("PREGADOR");
            EsperaNaTela("PREGADOR");
            Assert.Equal(new[] { "Celular", "PREGADOR" }, _obs.Passou);
        }

        [Fact]
        public void Com_a_imagem_parada_a_cena_pedida_tambem_entra_na_chegada()
        {
            LigarCom();
            Esconder(alvo: "PREGADOR");
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.True(_obs.Congelada(Ptz));
            Assert.Equal("LOUVOR", _obs.NaTela);
            _cliente.Revelar("PREGADOR");
            EsperaNaTela("PREGADOR");
            Assert.Empty(Filtros());
        }

        [Fact]
        public void Cena_pedida_que_nao_mostra_a_camera_entra_na_hora_e_ja_esconde_o_giro()
        {
            LigarCom();
            Esconder("Celular", "Letra");
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.Equal("Letra", _obs.NaTela);
            _cliente.Revelar("Letra");
            Thread.Sleep(500);
            Assert.Equal(new[] { "Letra" }, _obs.Passou);
        }

        [Fact]
        public void Camera_fora_do_ar_gira_sem_mexer_no_que_esta_na_live()
        {
            LigarCom(o => o.NaTela = o.Programa = "Letra");
            Stopwatch t = Stopwatch.StartNew();
            Esconder("Celular");
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.InRange(t.ElapsedMilliseconds, 0, 120);
            _cliente.Revelar(null);
            Thread.Sleep(400);
            Assert.Empty(_obs.Passou);
            Assert.Empty(Filtros());
        }

        [Theory]
        [InlineData("PREGADOR")]  // mostra a mesma câmera
        [InlineData("Não existe")]
        public void Cobertura_que_nao_serve_vira_imagem_parada(string cobertura)
        {
            LigarCom();
            Esconder(cobertura);
            Assert.Equal(RespostaObs.Sim, Resposta());
            Assert.True(_obs.Congelada(Ptz));
            Assert.Empty(_obs.Passou);
        }

        [Fact]
        public void No_modo_estudio_nunca_pede_uma_troca_no_meio_de_outra()
        {
            LigarCom(o => { o.Previa = "PREGADOR"; o.Transicao = 250; });
            for (int i = 0; i < 4; i++)
            {
                Esconder("Celular", i % 2 == 0 ? "PREGADOR" : "LOUVOR");
                _cliente.Revelar(i % 2 == 0 ? "PREGADOR" : "LOUVOR"); // pegaram a câmera na mão logo em seguida
            }
            Espera(() => _obs.Passou.Count == 8, "fazer as oito trocas", 8000);
            Assert.Equal(0, _obs.Ignoradas);
            Assert.Equal("LOUVOR", _obs.NaTela);

            _obs.TrocarCena("Letra"); // a pessoa clicou em Transição, e a tecla vem logo atrás
            _cliente.Mostrar("PREGADOR");
            EsperaNaTela("PREGADOR");
            Assert.Equal(0, _obs.Ignoradas);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Quem_troca_de_cena_no_obs_no_meio_do_caminho_manda(bool coberta)
        {
            LigarCom();
            Esconder(coberta ? "Celular" : null, "PREGADOR");
            Resposta();
            _obs.TrocarCena("Letra");
            EsperaNaTela("Letra");
            _cliente.Revelar("PREGADOR");
            Thread.Sleep(500);
            Assert.Equal("Letra", _obs.NaTela);
            Assert.Empty(Filtros());
        }

        [Fact]
        public void Quem_troca_no_obs_depois_de_outra_tecla_tambem_manda()
        {
            LigarCom();
            Esconder("Celular");
            Resposta();
            _cliente.Mostrar("Letra");
            EsperaNaTela("Letra");
            Thread.Sleep(200);
            _obs.TrocarCena("PREGADOR");
            EsperaNaTela("PREGADOR");
            _cliente.Revelar("Letra");
            Thread.Sleep(500);
            Assert.Equal("PREGADOR", _obs.NaTela);
        }

        [Theory]
        [InlineData("queda")]
        [InlineData("fechar")]
        [InlineData("desligar")]
        public void A_live_nao_fica_na_cena_de_cobertura_se_a_conversa_acaba(string oQue)
        {
            LigarCom();
            Esconder("Celular");
            Resposta();
            if (oQue == "queda") _obs.Derrubar();
            if (oQue == "fechar") _cliente.Dispose();
            if (oQue == "desligar") _cliente.Desligar();
            EsperaNaTela("LOUVOR");
        }

        [Theory]
        [InlineData("mostrar")]
        [InlineData("esconder")]
        public void Depois_de_outra_cena_pedida_a_queda_nao_devolve_a_de_antes(string como)
        {
            LigarCom();
            Esconder("Celular");
            Resposta();
            if (como == "mostrar") _cliente.Mostrar("Letra"); else Esconder("Celular", "Letra");
            EsperaNaTela("Letra");
            Thread.Sleep(200);
            int antes = _obs.Ligacoes;
            _obs.Derrubar();
            Espera(() => _obs.Ligacoes > antes, "ligar de novo");
            Thread.Sleep(600);
            Assert.Equal("Letra", _obs.NaTela);
        }

        [Theory]
        [InlineData("fechar")]
        [InlineData("desligar")]
        public void Quem_sai_no_meio_deixa_a_live_na_cena_pedida(string oQue)
        {
            LigarCom();
            Esconder("Celular", "PREGADOR");
            Resposta();
            Thread.Sleep(300);
            _obs.Mudo = true; // o OBS demora a responder um pedido, e a ordem e a saída chegam juntas enquanto isso
            _obs.Avisar("InputCreated");
            Thread.Sleep(250);
            Task.Delay(200).ContinueWith(_ => _obs.Mudo = false);
            _cliente.Revelar("PREGADOR");
            if (oQue == "fechar") _cliente.Dispose(); else _cliente.Desligar();
            EsperaNaTela("PREGADOR");
            Assert.Equal(new[] { "Celular", "PREGADOR" }, _obs.Passou);
        }

        [Fact]
        public void Mostrar_troca_a_cena_sem_esconder_nada()
        {
            LigarCom();
            _cliente.Mostrar("PREGADOR");
            EsperaNaTela("PREGADOR");
            _cliente.Mostrar("PREGADOR"); // já está nela
            _cliente.Mostrar("Não existe");
            Thread.Sleep(400);
            Assert.Equal(new[] { "PREGADOR" }, _obs.Passou);
        }

        [Fact]
        public void Fotografa_so_a_camera()
        {
            LigarCom();
            _cliente.Fotografar(Ptz, "4");
            Espera(() => !_fotos.IsEmpty, "fotografar");
            Assert.Equal(new[] { "4", "foto de Câmera PTZ" }, new[] { _fotos.Single().Key, _fotos.Single().Value.Trim() });
            _cliente.Fotografar("Não existe", "5");
            _obs.Escura = true;
            _cliente.Fotografar(Ptz, "6");
            Thread.Sleep(300);
            Assert.Single(_fotos);
        }
    }
}
