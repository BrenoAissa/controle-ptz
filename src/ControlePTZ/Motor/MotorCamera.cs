using System;
using System.Collections.Generic;
using System.Linq;

namespace ControlePTZ.Motor
{
    public interface IFabricaCameras
    {
        IList<CameraDisponivel> Listar();
        ICamera Abrir(string id);
    }

    /// <summary>
    /// Dono da câmera: acha, conecta, reconecta, move e avisa o painel. Não tem relógio próprio:
    /// quem usa chama <see cref="Tick"/> umas cem vezes por segundo, sempre na mesma thread.
    /// </summary>
    public sealed class MotorCamera : IDisposable
    {
        public const string Automatica = "auto";
        private const int EntreTentativas = 2000, EntreLeituras = 2000, MesmoGesto = 3000;
        /// <summary>O passo de uma PTZ comum, para prever quando ela chega: o giro, a lente de ponta a ponta e o arranque.</summary>
        private const double GrausPorSegundo = 100, SegundosDaLente = 2.5;
        private const int Arranque = 300;
        /// <summary>Indo pela memória da câmera (VISCA), ninguém avisa que ela chegou.</summary>
        private const int ViagemSemNoticia = 2500;

        private readonly IFabricaCameras _fabrica;
        private readonly Action<Evento> _emitir;
        private readonly Dictionary<Ajuste, int> _ajustes = new Dictionary<Ajuste, int>();
        private readonly List<Posicao> _historico = new List<Posicao>();
        private readonly HashSet<string> _semMovimento = new HashSet<string>();
        /// <summary>Câmeras que aceitam o comando de girar e não saem do lugar. O painel guarda isso de um dia para o outro.</summary>
        private readonly HashSet<string> _porPosicao = new HashSet<string>();
        private Dictionary<string, JeitoDaCamera> _jeitos = new Dictionary<string, JeitoDaCamera>();

        private ICamera _camera;
        private Movimentador _mov;
        private CameraDisponivel _aberta;
        private TesteDaCamera _teste;
        private string _querida, _preferida, _problema = "Procurando a câmera…", _destino, _ultimoEstado, _imagem = "padrao";
        private Posicao _parada;
        private int? _zoomLido;
        private bool? _focoAuto;
        /// <summary>O que a pessoa escolheu no botão do foco. Nulo enquanto ela não escolheu: vale o que a câmera disser.</summary>
        private bool? _focoQuerido;
        private int? _focoVisto;
        private int _refixacoes;
        private bool _contraluz, _seguindo, _menu, _dormindo;
        /// <summary>Passos acima ou abaixo do normal.</summary>
        private int? _brilho;
        /// <summary>A câmera já contou onde está. Ter o controle de posição não garante isso, e sem isso não há cena.</summary>
        private bool _sabeOnde;
        /// <summary>Ela contava onde estava e deixou de responder.</summary>
        private bool _calada;
        /// <summary>A conexão acabou e a câmera pode estar andando. A parada vai assim que ela voltar.</summary>
        private bool _ficouAndando;
        private long _tentarEm, _lerEm, _lerZoomEm, _vigiarEm, _vivoEm, _estadoEm, _pararFocoEm;
        private long _ultimoManual = long.MinValue / 2;
        /// <summary>Antes desta hora, a câmera não pode ter chegado, mesmo que diga que sim.</summary>
        private long _previsaoEm;

        public MotorCamera(IFabricaCameras fabrica, Action<Evento> emitir)
        {
            _fabrica = fabrica;
            _emitir = emitir;
        }

        public void Receber(Pedido p, long agora)
        {
            switch (p.Tipo)
            {
                case "abrir":
                    Soltar(agora);
                    _ficouAndando |= p.Liga;
                    _querida = p.Id;
                    _preferida = p.Nome;
                    _problema = "Procurando a câmera…";
                    _semMovimento.Clear();
                    _porPosicao.Clear();
                    _porPosicao.UnionWith(p.PorPosicao ?? new string[0]);
                    _jeitos = p.Jeitos == null ? new Dictionary<string, JeitoDaCamera>() : new Dictionary<string, JeitoDaCamera>(p.Jeitos);
                    _tentarEm = agora;
                    return;
                case "listar":
                    AvisarDemora();
                    _emitir(new Evento { Tipo = "cameras", Cameras = _fabrica.Listar().ToArray() });
                    return;
                case "ajustarPara":
                    _ajustes[LerAjuste(p.Id)] = p.N;
                    if (_camera != null) Protegido(agora, () => { Reaplicar(); LerAjustes(); });
                    return;
            }
            if (_camera == null)
            {
                if (p.Tipo != "mover" && p.Tipo != "parar") Avisar(_problema);
                return;
            }
            Protegido(agora, () => Atender(p, agora));
        }

        public void Tick(long agora)
        {
            if (agora >= _vivoEm)
            {
                _vivoEm = agora + 1000;
                _emitir(new Evento { Tipo = "vivo" });
            }
            if (_camera != null) Protegido(agora, () => Acompanhar(agora));
            else if (_querida != null && agora >= _tentarEm) Procurar(agora);
            ContarEstado(agora);
        }

        public void Dispose() => Soltar(0);

        // ---------- pedidos ----------

        /// <summary>O painel só pede o que a câmera tem. O que escapar em uma troca de câmera é ignorado aqui.</summary>
        private void Atender(Pedido p, long agora)
        {
            bool mexe = !(p.Tipo == "mover" && p.X == 0 && p.Y == 0 && p.Z == 0);
            if (_teste != null && mexe && p.Tipo != "testar") CancelarTeste(agora);

            Recursos r = _camera.Recursos;
            switch (p.Tipo)
            {
                case "mover":
                    if (mexe) Manual(agora);
                    _mov.Mover(p.X, p.Y, p.Z, agora);
                    break;
                case "parar": _mov.Parar(agora); break;
                case "zoom": Manual(agora); _mov.PassoZoom(p.N, agora); break;
                case "zoomPara": Manual(agora); _mov.ZoomPara(p.X, agora); break;
                case "ir":
                    SoltarSeguir();
                    Lembrar();
                    Viajar(p.Id, p.Posicao, agora);
                    break;
                case "voltar":
                    if (_historico.Count == 0) { Avisar("Não há posição anterior."); break; }
                    SoltarSeguir();
                    Posicao anterior = _historico[_historico.Count - 1];
                    _historico.RemoveAt(_historico.Count - 1);
                    Viajar("voltar", anterior, agora);
                    break;
                case "centro": Centro(r, agora); break;
                case "ler":
                    Posicao guardada = LerPosicao();
                    if (_focoQuerido != null) guardada.FocoAutomatico = _focoQuerido;
                    _emitir(new Evento { Tipo = "leitura", Id = p.Id, Posicao = guardada, Certo = true });
                    // O Windows conta a direção em graus inteiros. Indo até lá, a equipe vê na hora o quadro que vai se repetir.
                    _mov.Ir(guardada, agora);
                    break;
                case "memoria":
                    if (!r.PresetsNaCamera) break;
                    if (!p.Liga) { SoltarSeguir(); Lembrar(); _parada = null; _mov.Entregar(agora); }
                    _camera.Memoria(p.Liga, p.N);
                    _emitir(new Evento { Tipo = p.Liga ? "leitura" : "chegou", Id = p.Id, Certo = true, N = p.Liga ? 0 : ViagemSemNoticia });
                    break;
                case "ajustar": AjustarUmPasso(LerAjuste(p.Id), p.N); break;
                case "ajusteNormal":
                    Faixa normal = r.FaixaDe(LerAjuste(p.Id));
                    if (normal != null) Ajustar(LerAjuste(p.Id), normal.Padrao);
                    break;
                case "contraluz":
                    if (r.Contraluz == null) break;
                    Ajustar(Ajuste.Contraluz, p.Liga ? r.Contraluz.Max : r.Contraluz.Min);
                    _contraluz = p.Liga;
                    break;
                case "imagem": MudarImagem(p.Id); break;
                case "foco":
                    if (!r.FocoAutomatico) break;
                    _camera.FocoAutomatico(p.Liga);
                    EscolherFoco(p.Liga);
                    break;
                case "focoPasso": FocarUmPasso(p.N, agora); break;
                case "funcao": Funcao((Funcao)Enum.Parse(typeof(Funcao), p.Id), p.Liga, agora); break;
                case "testar":
                    if (_teste != null) break;
                    _mov.Parar(agora);
                    _teste = new TesteDaCamera(_camera, _mov, agora);
                    break;
            }
        }

        private void Viajar(string id, Posicao destino, long agora)
        {
            _previsaoEm = agora + Previsao(LerPosicao(), destino);
            _destino = id;
            _parada = destino;
            _refixacoes = 0;
            // O foco só muda de modo no botão. Com ele fixo, a cena volta à distância gravada nela.
            bool fixo = (_focoQuerido ?? _focoAuto) == false;
            _mov.Ir(new Posicao
            {
                Pan = destino.Pan, Tilt = destino.Tilt, Zoom = destino.Zoom,
                Foco = fixo ? destino.Foco : null, FocoAutomatico = destino.FocoAutomatico
            }, agora);
        }

        /// <summary>
        /// O menor tempo que o caminho leva, pela distância. Há câmera que responde com o destino enquanto ainda gira, e quem esconde o
        /// giro na live precisa saber quanto falta.
        /// </summary>
        private int Previsao(Posicao de, Posicao ate)
        {
            Recursos r = _camera.Recursos;
            double giro = Math.Max(Distancia(de.Pan, ate.Pan), Distancia(de.Tilt, ate.Tilt)) / GrausPorSegundo;
            double lente = r.Zoom == null || de.Zoom == null || ate.Zoom == null ? 0
                : Math.Abs(Movimentador.FracaoDoZoom(r.Zoom, ate.Zoom.Value) - Movimentador.FracaoDoZoom(r.Zoom, de.Zoom.Value)) * SegundosDaLente;
            double maior = Math.Max(giro, lente);
            return maior == 0 ? 0 : Arranque + (int)(maior * 1000);
        }

        private static double Distancia(int? a, int? b) => a == null || b == null ? 0 : Math.Abs(a.Value - b.Value);

        private void Centro(Recursos r, long agora)
        {
            if (_menu) { _camera.Centro(); return; } // com o menu aberto, a casinha do controle é o OK
            SoltarSeguir();
            Lembrar();
            if (r.PresetsNaCamera || (r.Pan == null && r.Tilt == null))
            {
                _parada = null;
                _mov.Entregar(agora);
                _camera.Centro();
                _mov.ZoomPara(0, agora);
                _emitir(new Evento { Tipo = "chegou", Id = "centro", Certo = true, N = ViagemSemNoticia });
                return;
            }
            Viajar("centro", new Posicao { Pan = Meio(r.Pan), Tilt = Meio(r.Tilt), Zoom = r.Zoom?.Min }, agora);
        }

        private static int? Meio(Faixa faixa) => faixa == null ? (int?)null : faixa.Min <= 0 && faixa.Max >= 0 ? 0 : faixa.Padrao;

        private void Manual(long agora)
        {
            SoltarSeguir();
            _destino = null;
            if (agora - _ultimoManual > MesmoGesto) Lembrar();
            _ultimoManual = agora;
            _parada = null;
            _refixacoes = 0;
            _lerZoomEm = Math.Min(_lerZoomEm, agora + 200);
        }

        /// <summary>Guarda onde a câmera estava parada, para o botão Voltar.</summary>
        private void Lembrar()
        {
            if (_parada?.Pan == null && _parada?.Tilt == null) return;
            Posicao topo = _historico.LastOrDefault();
            if (topo != null && topo.Pan == _parada.Pan && topo.Tilt == _parada.Tilt && topo.Zoom == _parada.Zoom) return;
            _historico.Add(_parada);
            if (_historico.Count > 30) _historico.RemoveAt(0);
        }

        private void SoltarSeguir()
        {
            if (!_seguindo) return;
            _seguindo = false;
            _camera.Funcao(Motor.Funcao.Seguir, false);
        }

        private void Funcao(Funcao funcao, bool ligar, long agora)
        {
            Recursos r = _camera.Recursos;
            bool tem = funcao == Motor.Funcao.Seguir ? r.Seguir : funcao == Motor.Funcao.Menu ? r.Menu
                : funcao == Motor.Funcao.Dormir ? r.Dormir : r.Recalibrar;
            if (!tem) return;
            _mov.Entregar(agora);
            _camera.Funcao(funcao, ligar);
            if (funcao == Motor.Funcao.Seguir) _seguindo = ligar;
            if (funcao == Motor.Funcao.Menu) _menu = ligar;
            if (funcao == Motor.Funcao.Dormir) _dormindo = ligar;
        }

        // ---------- imagem e foco ----------

        private static Ajuste LerAjuste(string nome) => (Ajuste)Enum.Parse(typeof(Ajuste), nome);

        private static int PassoDe(Faixa faixa) => Math.Max(Math.Max(1, faixa.Passo), (int)Math.Round((faixa.Max - faixa.Min) / 14.0));

        private void AjustarUmPasso(Ajuste ajuste, int passos)
        {
            Faixa faixa = _camera.Recursos.FaixaDe(ajuste);
            if (faixa == null) return;
            Ajustar(ajuste, faixa.Ajustar((_camera.LerAjuste(ajuste) ?? faixa.Padrao) + passos * PassoDe(faixa)));
        }

        private void Ajustar(Ajuste ajuste, int valor)
        {
            Faixa faixa = _camera.Recursos.FaixaDe(ajuste);
            _camera.Ajustar(ajuste, valor);
            _ajustes[ajuste] = valor;
            if (ajuste == Ajuste.Brilho) _brilho = PassosDoNormal(faixa, valor);
            _emitir(new Evento
            {
                Tipo = "ajustado", Id = ajuste.ToString(), Texto = valor.ToString(), Certo = valor > faixa.Min && valor < faixa.Max,
                N = PassosDoNormal(faixa, valor)
            });
        }

        private static int PassosDoNormal(Faixa faixa, int valor) => (int)Math.Round((valor - faixa.Padrao) / (double)PassoDe(faixa));

        private void MudarImagem(string qual)
        {
            Recursos r = _camera.Recursos;
            if (r.Contraste == null && r.Saturacao == null) return;
            foreach (Ajuste ajuste in new[] { Ajuste.Contraste, Ajuste.Saturacao })
            {
                Faixa f = r.FaixaDe(ajuste);
                if (f == null) continue;
                Ajustar(ajuste, f.Ajustar(qual == "viva" ? f.Padrao + 0.3 * (f.Max - f.Padrao) : qual == "suave" ? f.Padrao - 0.3 * (f.Padrao - f.Min) : f.Padrao));
            }
            _imagem = qual;
        }

        private void FocarUmPasso(int sentido, long agora)
        {
            Recursos r = _camera.Recursos;
            if (r.Foco != null)
            {
                int onde = _camera.Ler(Eixo.Foco) ?? r.Foco.Padrao;
                int passo = Math.Max(Math.Max(1, r.Foco.Passo), (r.Foco.Max - r.Foco.Min) / 40);
                _camera.Apontar(Eixo.Foco, r.Foco.Ajustar(onde + sentido * passo));
            }
            else if (r.VelocidadeFoco > 0)
            {
                if (_focoAuto != false) _camera.FocoAutomatico(false);
                _camera.Girar(Eixo.Foco, sentido);
                _pararFocoEm = agora + 150;
            }
            else return;
            EscolherFoco(false);
        }

        private void EscolherFoco(bool automatico)
        {
            _focoQuerido = _focoAuto = automatico;
            _focoVisto = null;
            _refixacoes = 0;
        }

        /// <summary>
        /// Há câmera que volta sozinha ao automático depois do zoom ou ao religar. Se a pessoa fixou o foco, ele é fixado de novo
        /// assim que a distância se acalma. A câmera que não aceita é deixada em paz, e a tela mostra o que ela faz.
        /// </summary>
        private void ConferirFoco(Posicao lida, long agora)
        {
            if (lida.FocoAutomatico == null) return;
            bool escapou = lida.FocoAutomatico == true && _focoQuerido == false && _teste == null && _refixacoes < 3;
            _focoAuto = !escapou && lida.FocoAutomatico.Value;
            if (!escapou) return;
            _lerEm = agora + 600;
            if (lida.Foco != _focoVisto) { _focoVisto = lida.Foco; return; }
            _camera.FocoAutomatico(false);
            _refixacoes++;
        }

        private void Reaplicar()
        {
            foreach (KeyValuePair<Ajuste, int> a in _ajustes.ToArray())
            {
                Faixa faixa = _camera.Recursos.FaixaDe(a.Key);
                if (faixa != null) _camera.Ajustar(a.Key, faixa.Ajustar(a.Value));
            }
        }

        // ---------- conexão ----------

        /// <summary>
        /// Procurar e abrir passam pelo driver, que pode levar vários segundos e segura esta thread.
        /// Sem este aviso, o painel tomaria a espera por travamento e trocaria o motor no meio da conexão.
        /// </summary>
        private void AvisarDemora() => _emitir(new Evento { Tipo = "demora" });

        private void Procurar(long agora)
        {
            _tentarEm = agora + EntreTentativas;
            AvisarDemora();
            try
            {
                if (_querida != Automatica)
                {
                    CameraDisponivel info = _fabrica.Listar().FirstOrDefault(c => c.Id == _querida) ?? new CameraDisponivel { Id = _querida, Chave = _querida.Split(':')[0] };
                    Assumir(_fabrica.Abrir(_querida), info, agora);
                    return;
                }
                ProcurarNoUsb(agora);
            }
            catch (CameraException e) { _problema = e.Message; }
        }

        private void ProcurarNoUsb(long agora)
        {
            CameraDisponivel[] lista = _fabrica.Listar().Where(c => c.Id.StartsWith("usb:")).OrderByDescending(c => c.Chave == _preferida).ToArray();
            _semMovimento.RemoveWhere(id => lista.All(c => c.Id != id));

            ICamera melhor = null;
            CameraDisponivel melhorInfo = null;
            foreach (CameraDisponivel info in lista.Where(c => !_semMovimento.Contains(c.Id)))
            {
                ICamera camera;
                try { camera = _fabrica.Abrir(info.Id); }
                catch (CameraException) { continue; }
                int nota = Nota(camera.Recursos);
                if (nota == 0) _semMovimento.Add(info.Id);
                if (nota > (melhor == null ? 0 : Nota(melhor.Recursos)))
                {
                    melhor?.Dispose();
                    melhor = camera;
                    melhorInfo = info;
                }
                else camera.Dispose();
                if (melhor != null && info.Chave == _preferida) break;
            }
            if (melhor != null) { Assumir(melhor, melhorInfo, agora); return; }
            _problema = lista.Length == 0
                ? "Nenhuma câmera no USB. Confira o cabo e se a câmera está ligada na tomada."
                : $"Achei \"{lista[0].Nome}\", mas ela não aceita movimento pelo USB.";
        }

        /// <summary>Câmera com motor ganha de webcam que só recorta a imagem.</summary>
        private static int Nota(Recursos r) => r.VelocidadePan > 0 || r.VelocidadeTilt > 0 ? 3 : r.Pan != null || r.Tilt != null ? 2 : r.Zoom != null ? 1 : 0;

        private void Assumir(ICamera camera, CameraDisponivel info, long agora)
        {
            if (_aberta != null && _aberta.Chave != info.Chave)
            {
                _historico.Clear();
                _ajustes.Clear();
                _imagem = "padrao";
                _focoQuerido = null;
            }
            _refixacoes = 0;
            _camera = camera;
            _mov = new Movimentador(camera);
            _aberta = info;
            _problema = null;
            _seguindo = _menu = _dormindo = _sabeOnde = _calada = false;
            _vigiarEm = agora + EntreLeituras;
            Protegido(agora, () =>
            {
                if (_ficouAndando) _mov.PararDeVez(agora);
                _ficouAndando = false;
                _mov.Preferir(_porPosicao.Contains(info.Chave));
                if (_jeitos.TryGetValue(info.Chave, out JeitoDaCamera jeito)) _mov.Lembrar(jeito.Giro, jeito.Zoom);
                Reaplicar();
                Reler(agora);
                LerAjustes();
            });
        }

        private JeitoDaCamera Jeito() =>
            _mov.GiroQueAnda == null && _mov.ZoomQueAnda == null ? null : new JeitoDaCamera { Giro = _mov.GiroQueAnda, Zoom = _mov.ZoomQueAnda };

        private void LerAjustes()
        {
            Faixa brilho = _camera.Recursos.Brilho;
            int? valor = brilho == null ? null : _camera.LerAjuste(Ajuste.Brilho);
            _brilho = valor == null ? (int?)null : PassosDoNormal(brilho, valor.Value);
            Faixa contraluz = _camera.Recursos.Contraluz;
            _contraluz = contraluz != null && _camera.LerAjuste(Ajuste.Contraluz) == contraluz.Max;
        }

        private void Soltar(long agora)
        {
            if (_camera == null) return;
            _ficouAndando |= _mov.AndouHaPouco(agora);
            if (_mov.AndaPorPosicao == true) _porPosicao.Add(_aberta.Chave);
            else if (_mov.AndaPorPosicao == false) _porPosicao.Remove(_aberta.Chave);
            if (Jeito() != null) _jeitos[_aberta.Chave] = Jeito();
            try { _mov.Parar(0); } catch (CameraException) { }
            _camera.Dispose();
            _camera = null;
            _mov = null;
            _teste = null;
            _destino = null;
            _parada = null;
        }

        private void Protegido(long agora, Action acao)
        {
            try { acao(); }
            catch (CameraException e)
            {
                if (_camera == null) return;
                if (_camera.Viva()) { Avisar(e.Message); return; }
                Perder(agora);
            }
        }

        private void Perder(long agora)
        {
            Soltar(agora);
            _problema = "A câmera parou de responder. Confira o cabo.";
            _tentarEm = agora + 500;
        }

        // ---------- acompanhamento ----------

        private void Acompanhar(long agora)
        {
            bool viajava = _mov.Viajando;
            _mov.Tick(agora);
            if (_teste != null)
            {
                if (_teste.Avancar(agora)) ContarTeste(false);
                else { ContarTeste(true); _teste = null; }
            }
            else if (viajava && !_mov.Viajando && _destino != null)
            {
                _emitir(new Evento { Tipo = "chegou", Id = _destino, Certo = _mov.ChegouCerto, N = (int)Math.Max(0, _previsaoEm - agora) });
                _destino = null;
            }
            if (_pararFocoEm != 0 && agora >= _pararFocoEm)
            {
                _pararFocoEm = 0;
                _camera.Girar(Eixo.Foco, 0);
            }
            if (agora >= _vigiarEm)
            {
                _vigiarEm = agora + EntreLeituras;
                if (!_camera.Viva()) { Perder(agora); return; }
            }
            if (_mov.Movendo || _mov.Viajando) _lerEm = agora + 400;
            else if (agora >= _lerEm) Reler(agora);
            if (agora >= _lerZoomEm)
            {
                bool mexendo = _mov.Movendo || _mov.Viajando || agora - _ultimoManual < 1500;
                _lerZoomEm = mexendo ? agora + 200 : long.MaxValue;
                if (_camera.Recursos.Zoom != null) _zoomLido = _camera.Ler(Eixo.Zoom);
            }
            else if (_mov.Viajando && _lerZoomEm == long.MaxValue) _lerZoomEm = agora;
        }

        private double _ultimoProgresso = -1;

        private void ContarTeste(bool fim)
        {
            if (!fim && _teste.Progresso == _ultimoProgresso) return;
            _ultimoProgresso = fim ? -1 : _teste.Progresso;
            _emitir(new Evento { Tipo = "teste", Certo = fim, Progresso = fim ? 1 : _teste.Progresso, Texto = fim ? _teste.Relatorio() : _teste.Agora });
        }

        private void CancelarTeste(long agora)
        {
            _teste = null;
            _ultimoProgresso = -1;
            _mov.ComPressa = false;
            _mov.Parar(agora);
            _emitir(new Evento { Tipo = "teste", Id = "cancelado", Texto = "Teste interrompido." });
        }

        private void Reler(long agora)
        {
            _lerEm = agora + EntreLeituras;
            Posicao p = LerPosicao();
            _parada = p;
            bool respondeu = p.Pan != null || p.Tilt != null;
            if (respondeu && _calada && _mov.AndouHaPouco(agora)) _mov.PararDeVez(agora);
            _calada = _sabeOnde && !respondeu;
            _sabeOnde |= respondeu;
            _zoomLido = p.Zoom;
            ConferirFoco(p, agora);
        }

        private Posicao LerPosicao()
        {
            Recursos r = _camera.Recursos;
            return new Posicao
            {
                Pan = r.Pan == null ? null : _camera.Ler(Eixo.Pan),
                Tilt = r.Tilt == null ? null : _camera.Ler(Eixo.Tilt),
                Zoom = r.Zoom == null ? null : _camera.Ler(Eixo.Zoom),
                Foco = r.Foco == null ? null : _camera.Ler(Eixo.Foco),
                FocoAutomatico = r.FocoAutomatico ? _camera.LerFocoAutomatico() : null
            };
        }

        private void Avisar(string texto) => _emitir(new Evento { Tipo = "aviso", Texto = texto });

        private void ContarEstado(long agora)
        {
            if (agora < _estadoEm) return;
            _estadoEm = agora + 80;
            EstadoCamera estado = MontarEstado();
            string texto = Json.Escrever(estado);
            if (texto == _ultimoEstado) return;
            _ultimoEstado = texto;
            _emitir(new Evento { Tipo = "estado", Estado = estado });
        }

        private EstadoCamera MontarEstado()
        {
            if (_camera == null) return new EstadoCamera { Problema = _problema };
            Recursos r = _camera.Recursos;
            return new EstadoCamera
            {
                Conectada = true,
                Id = _aberta.Id,
                Nome = _aberta.Nome ?? _camera.Nome,
                Chave = _aberta.Chave,
                Tem = Capacidades(r).ToArray(),
                Zoom = r.Zoom == null || _zoomLido == null ? 0 : Math.Round(Movimentador.FracaoDoZoom(r.Zoom, _zoomLido.Value), 3),
                Vezes = r.Zoom == null || r.Zoom.Min <= 0 || _zoomLido == null ? 0 : Math.Round(_zoomLido.Value / (double)r.Zoom.Min, 1),
                Movendo = _mov.Movendo,
                Viajando = _mov.Viajando,
                Testando = _teste != null,
                FocoAuto = _focoAuto,
                Contraluz = _contraluz,
                Brilho = _brilho,
                Imagem = _imagem,
                Seguindo = _seguindo,
                MenuAberto = _menu,
                Dormindo = _dormindo,
                PorPosicao = _mov.AndaPorPosicao,
                Jeito = Jeito()
            };
        }

        private IEnumerable<string> Capacidades(Recursos r)
        {
            bool posicao = r.Pan != null || r.Tilt != null;
            if (posicao || r.VelocidadePan > 0 || r.VelocidadeTilt > 0) yield return "mover";
            if (r.Zoom != null || r.VelocidadeZoom > 0) yield return "zoom";
            if (r.Zoom != null) yield return "barraZoom";
            if (_sabeOnde || r.PresetsNaCamera) yield return "presets";
            if (posicao || r.PresetsNaCamera) yield return "centro";
            if (_sabeOnde) yield return "voltar";
            if (r.PresetsNaCamera) yield return "memoria";
            if (r.FocoAutomatico) yield return "focoAuto";
            if (r.Foco != null || r.VelocidadeFoco > 0) yield return "foco";
            if (r.Brilho != null) yield return "brilho";
            if (r.Contraluz != null) yield return "contraluz";
            if (r.Contraste != null || r.Saturacao != null) yield return "imagem";
            if (r.Seguir) yield return "seguir";
            if (r.Menu) yield return "menu";
            if (r.Dormir) yield return "dormir";
            if (r.Recalibrar) yield return "recalibrar";
        }
    }
}
