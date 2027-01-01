using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;

namespace ControlePTZ.Nucleo
{
    /// <summary>
    /// As regras do painel: o que cada tecla faz, os presets e o que aparece na tela.
    /// Não conhece janela, teclado nem câmera; por isso dá para testar o aplicativo inteiro sem eles.
    /// </summary>
    public sealed class Central
    {
        private const int GravarEsquecido = 20000;
        /// <summary>O que não tem volta fácil no ar pede a tecla segurada: gravar por cima de uma cena e ir ao centro.</summary>
        private const int TempoSegurando = 800;
        private const int DesfazerVale = 120000, SemNoticiaDaViagem = 2500;
        private const int Renovar = 100;
        private const int TelaCalada = 500;
        private const int EsperaDaDigitacao = 2000;
        private const string DaRede = "rede:", Procurando = "Procurando a câmera…", Reconectando = "Reconectando a câmera…";
        private const string ObsMudo = "O OBS não respondeu";
        /// <summary>A câmera foi gravada parada, e a imagem ainda leva um tempo até o OBS. Na chegada, a folga já conta uma parte.</summary>
        private const int FotoDepoisDeGravar = 1200, FotoDepoisDeChegar = 700, FotoDepoisDeAparecer = 300;

        /// <summary>Devagar, normal e rápido.</summary>
        private static readonly double[] Giro = { 0.08, 0.35, 1 }, ZoomPorTecla = { 0.2, 0.5, 1 };
        private static readonly string[] Imagens = { "padrao", "viva", "suave" };

        /// <summary>A câmera parou, e a imagem dela ainda leva um tempo até o OBS.</summary>
        private static readonly int[] Folgas = { 200, 500, 1200 };
        private const int Experiencia = 2000;
        /// <summary>O máximo com outra cena no ar. Ela não parece um travamento, então dá para esperar mais do que com a imagem parada.</summary>
        private const int LimiteCoberta = 15000;
        /// <summary>O que cabe em uma tecla.</summary>
        private const int TamanhoDoNome = 14;
        private const string Experimentando = "experimentar";

        private static readonly Dictionary<string, string> NomeDaImagem = new Dictionary<string, string>
        {
            ["padrao"] = "padrão", ["viva"] = "viva", ["suave"] = "suave"
        };

        private readonly Action<Pedido> _motor;
        private readonly Armazem _armazem;
        private readonly Func<long> _relogio;
        private readonly IObs _obs;
        private readonly ImagemParada _quadro;
        private EstadoObs _estadoObs = new EstadoObs();
        private bool _ligandoObs;
        /// <summary>A cena que entra na live quando a câmera aparecer de novo. Nula: a que estava.</summary>
        private string _cenaPedida;
        /// <summary>A última cena que uma tecla pôs na live e a que estava antes dela, para o Voltar. Uma tecla só da live não mexeu na câmera.</summary>
        private string _cenaNossa, _cenaAntes;
        private bool _soALive;

        private Presets _presets;
        private Config _config;
        private long? _gravarPresetsEm, _gravarConfigEm;

        private readonly HashSet<Tecla> _fisicas = new HashSet<Tecla>(), _daTela = new HashSet<Tecla>();
        private double _joyX, _joyY;
        private long _telaEm, _renovadoEm;
        private bool _movendo;

        private bool _gravando;
        private long _gravarAte;
        /// <summary>A tecla que precisa continuar apertada, o que ela faz no fim do tempo e o que dizer se soltarem antes.</summary>
        private Tecla _segurando;
        private long _seguraAte;
        private Action _aoSegurar;
        private string _seSoltarem;

        private EstadoCamera _camera = new EstadoCamera();
        private CameraDisponivel[] _cameras;
        private TestePainel _teste;
        private bool _modo = true, _editando;
        private int? _selecionada, _atual;
        private string _mensagem = Procurando, _aviso, _versaoNova;
        private Action _desfazer;
        private int _desfazerDe;
        private long _desfazerAte;
        private string _destino;
        private long _partiuEm;
        /// <summary>As fotos guardadas e quando foram tiradas, e a tecla que espera uma.</summary>
        private Dictionary<string, DateTime> _fotos = new Dictionary<string, DateTime>();
        private int? _fotografar;
        private long _fotografarEm;

        public Central(Action<Pedido> motor, Armazem armazem, Func<long> relogio, IObs obs = null)
        {
            _motor = motor;
            _armazem = armazem;
            _relogio = relogio;
            _obs = obs;
            _quadro = new ImagemParada(() => _obs.Esconder(new Troca { Fontes = FontesDaCamera(), Cobertura = Cobertura, Alvo = _cenaPedida }),
                () => _obs.Revelar(_cenaPedida), VoltouAoVivo);
        }

        public void Comecar()
        {
            _config = _armazem.Ler<Config>("config") ?? new Config();
            _presets = _armazem.Ler<Presets>("presets") ?? Sugeridos();
            _fotos = _armazem.Fotos();
            if (_armazem.Aviso != null) Falar("" + _armazem.Aviso);
            if (_config.Obs != null) _obs?.Ligar(Cofre.Abrir(_config.Obs.Senha), _config.Obs.Porta);
            if (_config.Obs?.Junto == true) _obs?.Abrir(false);
            AbrirCamera();
        }

        private void AbrirCamera(bool ficouAndando = false) =>
            _motor(new Pedido
            {
                Tipo = "abrir", Id = _config.Camera, Nome = _config.UltimaChave, Liga = ficouAndando, PorPosicao = _config.PorPosicao.ToArray(),
                Jeitos = new Dictionary<string, JeitoDaCamera>(_config.Jeitos)
            });

        public void Encerrar()
        {
            SoltarTudo();
            _quadro.Largar();
            GravarPendentes(long.MaxValue);
        }

        // ---------- entradas ----------

        public void Tecla(Tecla tecla, bool desceu) => Apertar(_fisicas, tecla, desceu);

        public void DefinirModo(bool camera)
        {
            if (_modo == camera) return;
            _modo = camera;
            SoltarTudo();
            Falar(camera ? "Teclado na câmera" : "Teclado solto: as teclas vão para os outros programas");
        }

        /// <summary>Problema que fica na tela até alguém resolver. Nulo quando passou.</summary>
        public void DefinirAviso(string texto) => _aviso = texto;

        /// <summary>Esquece tudo o que está apertado, sem tratar como toque: tela bloqueada, troca de modo, janela fechando.</summary>
        public void SoltarTudo()
        {
            _fisicas.Clear();
            _daTela.Clear();
            _joyX = _joyY = 0;
            EsquecerSegurada();
            Mexer(_relogio());
        }

        public void Tick()
        {
            long agora = _relogio();
            if (agora - _telaEm > TelaCalada && (_daTela.Count > 0 || _joyX != 0 || _joyY != 0))
            {
                _daTela.Clear();
                _joyX = _joyY = 0;
            }
            Mexer(agora);
            ConferirSegurada();
            _quadro.Tick(agora);
            Fotografar(agora);
            if (_destino != null && !_camera.Viajando && agora - _partiuEm > SemNoticiaDaViagem) _destino = null;
            if (agora >= _desfazerAte) _desfazer = null;
            if (_movendo) AdiarGravar();
            else if (_gravando && agora >= _gravarAte) DesistirDeGravar();
            GravarPendentes(agora);
        }

        public void Acao(AcaoPainel a)
        {
            _telaEm = _relogio();
            if (a.A != "vivo") AdiarGravar();
            switch (a.A)
            {
                case "vivo": break;
                case "soltar": SoltarTudo(); break;
                case "tecla":
                    if (Enum.TryParse(a.K, out Tecla tecla)) Apertar(_daTela, tecla, a.D);
                    break;
                case "joystick":
                    if (Travada("mover")) break;
                    if (a.X != 0 || a.Y != 0) ComecarManual(_joyX == 0 && _joyY == 0);
                    _joyX = a.X;
                    _joyY = a.Y;
                    Mexer(_telaEm);
                    break;
                case "scroll": Zoom(new Pedido { Tipo = "zoom", N = a.N }); break;
                case "zoomPara": Zoom(new Pedido { Tipo = "zoomPara", X = a.X }); break;
                case "velocidade":
                    _config.Velocidade = Math.Max(0, Math.Min(2, a.N));
                    LembrarConfig();
                    break;
                case "brilho": if (!Travada("brilho")) Pedir("ajustar", "Brilho", a.N); break;
                case "brilhoNormal": if (!Travada("brilho")) Pedir("ajusteNormal", "Brilho"); break;
                case "contraluz": if (!Travada("contraluz")) Pedir("contraluz", null, 0, !_camera.Contraluz); break;
                case "imagem": TrocarImagem(); break;
                case "foco": TrocarFoco(); break;
                case "focoPasso": Focar(a.N); break;
                case "seguir": case "menu": case "dormir": case "recalibrar": TrocarFuncao(a.A); break;
                case "editar": Editar(!_editando); break;
                case "nome": Mudar(c => c.Nome = (a.V ?? "").Trim()); break;
                case "cenaObs": EscolherCena(a.V); break;
                case "apagar": Apagar(); break;
                case "desfazer":
                    Action desfazer = _desfazer;
                    _desfazer = null;
                    desfazer?.Invoke();
                    break;
                case "fixar":
                    _config.Fixa = !_config.Fixa;
                    LembrarConfig();
                    Falar(_config.Fixa ? "Janela sempre por cima" : "Janela solta");
                    break;
                case "cameras": _motor(new Pedido { Tipo = "listar" }); break;
                case "camera": EscolherCamera(a.V); break;
                case "trocar": if (!Travada("mover")) Trocar(a.V); break;
                case "testar": Testar(); break;
                case "pararTeste": _motor(new Pedido { Tipo = "parar" }); break;
                case "fecharTeste": _teste = null; break;
                case "compacto": Encolher(); break;
                case "obsAbrir":
                    Falar("Abrindo o OBS…");
                    _ligandoObs = true;
                    _obs?.Abrir(true);
                    break;
                case "versaoNao":
                    _config.VersaoDispensada = _versaoNova;
                    _versaoNova = null;
                    LembrarConfig();
                    break;
                case "obsLigar": LigarObs(a.V, a.N); break;
                case "obsDesligar": case "obsGiro": case "obsCobertura": case "obsFonte": case "obsFolga": case "obsJunto": case "obsTestar": MudarObs(a); break;
                default: throw new ArgumentException("A tela pediu algo que não existe: " + a.A);
            }
        }

        public void Receber(Evento e)
        {
            switch (e.Tipo)
            {
                case "estado": MudouACamera(e.Estado); break;
                case "aviso": Falar(e.Texto); break;
                case "cameras": _cameras = e.Cameras; break;
                case "leitura": Gravar(int.Parse(e.Id.Substring("gravar ".Length)), e.Posicao); break;
                case "chegou":
                    _quadro.Chegou(e.Id, e.N + Folga, _relogio());
                    Chegou(e.Id, e.Certo, e.N);
                    break;
                case "ajustado": Ajustado(e); break;
                case "teste": MudouOTeste(e); break;
                case "reinicio":
                    MudouACamera(new EstadoCamera { Problema = Reconectando });
                    AbrirCamera(true);
                    break;
            }
        }

        public void MudouOObs(EstadoObs estado)
        {
            _estadoObs = estado;
            bool voltou = estado.Ligado && _mensagem == ObsMudo;
            if (!voltou && (!_ligandoObs || (!estado.Ligado && estado.Problema == null))) return;
            _ligandoObs = false;
            Falar(estado.Ligado ? "OBS ligado" : estado.Problema == "senha" ? "A senha do OBS não confere" : ObsMudo);
        }

        /// <summary>Um recado de fora das regras do painel, como o OBS que não abriu.</summary>
        public void Avisar(string texto) => Falar(texto);

        public void SaiuVersao(string versao) { if (versao != _config.VersaoDispensada) _versaoNova = versao; }

        public void Fotografou(string nome, byte[] jpg)
        {
            try { _armazem.GravarFoto(nome, jpg); }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException) { return; } // a tecla só continua sem foto
            _fotos[nome] = DateTime.Now;
        }

        public void Escondeu(RespostaObs resposta) => _quadro.Segurou(resposta, _relogio());

        // ---------- teclas ----------

        private static bool EhMovimento(Tecla t) => t == Nucleo.Tecla.Cima || t == Nucleo.Tecla.Baixo || t == Nucleo.Tecla.Esquerda
            || t == Nucleo.Tecla.Direita || t == Nucleo.Tecla.Mais || t == Nucleo.Tecla.Menos;

        private void Apertar(HashSet<Tecla> onde, Tecla tecla, bool desceu)
        {
            bool primeira = desceu && !_fisicas.Any(EhMovimento) && !_daTela.Any(EhMovimento);
            if (desceu ? !onde.Add(tecla) : !onde.Remove(tecla)) return;
            AdiarGravar();
            if (desceu) EsquecerSegurada();
            if (EhMovimento(tecla) || tecla == Nucleo.Tecla.Shift)
            {
                if (desceu && tecla != Nucleo.Tecla.Shift && !Travada(tecla == Nucleo.Tecla.Mais || tecla == Nucleo.Tecla.Menos ? "zoom" : "mover")) ComecarManual(primeira);
                _renovadoEm = 0;
                Mexer(_relogio());
                return;
            }
            if (!desceu)
            {
                if (tecla == _segurando) ConferirSegurada();
                return;
            }
            if (tecla >= Nucleo.Tecla.N0 && tecla <= Nucleo.Tecla.N9) { Numero(tecla - Nucleo.Tecla.N0); return; }
            switch (tecla)
            {
                case Nucleo.Tecla.Dividir: TrocarGravar(); break;
                case Nucleo.Tecla.Vezes: TrocarFoco(); break;
                case Nucleo.Tecla.Enter: Centro(); break;
                case Nucleo.Tecla.Virgula: if (!Travada("voltar")) Voltar(); break;
            }
        }

        private void Numero(int n)
        {
            if (_editando) { Selecionar(n); return; }
            if (Travada("presets") && (_gravando || CenaDaLive(n) == null)) return;
            if (!_gravando) { Ir(n); return; }
            void Confirmada() { _gravando = false; PedirGravacao(n); }
            if (!Pronta(n)) Confirmada();
            else PedirParaSegurar(Nucleo.Tecla.N0 + n, $"Segure para trocar {Rotulo(n)}…", $"O {n} já tem {Rotulo(n)}. Para trocar, segure o {n}.", Confirmada);
        }

        private void Centro()
        {
            if (Travada("centro")) return;
            if (_camera.MenuAberto) // com o menu aberto, a casinha do controle é o OK
            {
                _motor(new Pedido { Tipo = "centro" });
                Falar("Confirmado no menu");
                return;
            }
            PedirParaSegurar(Nucleo.Tecla.Enter, "Segure para ir ao centro…", "Para ir ao centro, segure a tecla.", () =>
            {
                LembrarDaLive(null, false);
                Partir("centro", null, "Indo para o centro…");
            });
        }

        /// <summary>Apertar de novo é o que se faz quando parece que não pegou. Segurar ninguém faz sem querer.</summary>
        private void PedirParaSegurar(Tecla tecla, string fala, string seSoltarem, Action faz)
        {
            _segurando = tecla;
            _seguraAte = _relogio() + TempoSegurando;
            _aoSegurar = faz;
            _seSoltarem = seSoltarem;
            Falar(fala);
        }

        private void ConferirSegurada()
        {
            if (_segurando == Nucleo.Tecla.Nenhuma) return;
            bool solta = !Apertada(_segurando);
            if (!solta && _relogio() < _seguraAte) return;
            Action faz = _aoSegurar;
            EsquecerSegurada();
            if (solta) Falar(_seSoltarem); else faz();
        }

        private void EsquecerSegurada()
        {
            _segurando = Nucleo.Tecla.Nenhuma;
            _aoSegurar = null;
        }

        // ---------- movimento ----------

        private bool Apertada(Tecla t) => _fisicas.Contains(t) || _daTela.Contains(t);
        private int VelocidadeAgora => Apertada(Nucleo.Tecla.Shift) ? 0 : _config.Velocidade;

        private void ComecarManual(bool primeira)
        {
            if (!primeira) return;
            _atual = null;
            _destino = null;
            if (!_gravando) Falar("Movendo na mão");
        }

        /// <summary>Enquanto algo estiver apertado, repete o pedido: se o painel se calar, o motor para a câmera.</summary>
        private void Mexer(long agora)
        {
            double giro = Giro[VelocidadeAgora];
            double x = Sentido(Nucleo.Tecla.Direita, Nucleo.Tecla.Esquerda), y = Sentido(Nucleo.Tecla.Cima, Nucleo.Tecla.Baixo);
            double z = Sentido(Nucleo.Tecla.Mais, Nucleo.Tecla.Menos) * ZoomPorTecla[VelocidadeAgora];
            x = Math.Max(-1, Math.Min(1, x + _joyX)) * giro;
            y = Math.Max(-1, Math.Min(1, y + _joyY)) * giro;
            if (!_camera.MenuAberto) // no menu escrito na imagem, a seta já aponta para o lado certo
            {
                if (Trocados.Contains("x")) x = -x;
                if (Trocados.Contains("y")) y = -y;
            }
            if (Travada("mover")) x = y = 0;
            if (Travada("zoom")) z = 0;
            if (x == 0 && y == 0 && z == 0)
            {
                if (_movendo) _motor(new Pedido { Tipo = "parar" });
                _movendo = false;
                return;
            }
            if (_movendo && agora - _renovadoEm < Renovar) return;
            _quadro.Largar();
            _movendo = true;
            _renovadoEm = agora;
            _motor(new Pedido { Tipo = "mover", X = x, Y = y, Z = z });
        }

        private int Sentido(Tecla mais, Tecla menos) => (Apertada(mais) ? 1 : 0) - (Apertada(menos) ? 1 : 0);

        private void Zoom(Pedido pedido)
        {
            if (Travada("zoom")) return;
            if (_atual != null && !_gravando) Falar("Zoom na mão");
            _atual = null;
            _destino = null;
            _quadro.Largar();
            _motor(pedido);
        }

        /// <summary>Quem parte para um lugar larga as setas: um dedo esquecido não pode cancelar o preset.</summary>
        /// <param name="cena">Cena que entra na live com a câmera já no lugar. Nula: fica a que estiver.</param>
        private void Partir(string tipo, Pedido pedido, string fala, string cena = null, bool jaEsta = false)
        {
            _fisicas.RemoveWhere(EhMovimento);
            _daTela.RemoveWhere(EhMovimento);
            _joyX = _joyY = 0;
            _movendo = false;
            _atual = null;
            pedido = pedido ?? new Pedido { Tipo = tipo };
            _destino = TeclaDoLugar(pedido.Id ?? tipo);
            _partiuEm = _relogio();
            _cenaPedida = cena;
            string cobertura = Cobertura;
            if (jaEsta || !PodeEsconder)
            {
                _quadro.Largar();
                if (cena != null) _obs.Mostrar(cena);
                Falar(fala);
                _motor(pedido);
                return;
            }
            bool cobrindo = (cobertura != null && _estadoObs.NoAr == cobertura) || MostraACamera(_estadoObs.NoAr);
            Falar(!cobrindo || (cena != null && !MostraACamera(cena)) ? fala : fala.TrimEnd('…') + (cobertura == null ? ", com a imagem parada…" : $", com {cobertura} no ar…"));
            if (_quadro.Ativa && cena != null && !MostraACamera(cena)) _obs.Mostrar(cena); // esta já esconde o resto do caminho
            _quadro.Limite = cobertura == null ? ImagemParada.LimiteParada : LimiteCoberta;
            _quadro.Partir(pedido.Id ?? tipo, escondida =>
            {
                if (!escondida)
                {
                    if (_cenaPedida != null) _obs.Mostrar(_cenaPedida);
                    Falar(fala + (cobertura == null ? " (o OBS não segurou a imagem)" : " (o OBS não trocou de cena)"));
                }
                _motor(pedido);
            }, _relogio());
        }

        /// <summary>Desfaz a última tecla: a câmera e a cena que ela pôs na live, se ninguém trocou no OBS depois.</summary>
        private void Voltar()
        {
            string cena = _cenaNossa != null && _estadoObs.NoAr == _cenaNossa && Existe(_cenaAntes) ? _cenaAntes : null;
            if (cena != null)
            {
                _cenaAntes = _cenaNossa;
                _cenaNossa = cena;
                if (_soALive) { PorNaLive(cena); return; }
            }
            Partir("voltar", null, "Voltando…", cena);
        }

        private static string TeclaDoLugar(string id) => id == "centro" ? "Enter" : id == "voltar" ? "Virgula" : "N" + id;

        /// <param name="falta">Quanto ainda pode faltar do caminho, para a câmera que não conta quando chega.</param>
        private void Chegou(string id, bool certo, int falta)
        {
            if (_destino == TeclaDoLugar(id)) _destino = null;
            if (id == "centro") Falar("No centro");
            else if (id == "voltar") Falar("Na posição anterior");
            else if (int.TryParse(id, out int n))
            {
                _atual = n;
                if (!_fotos.TryGetValue(NomeDaFoto(n), out DateTime tirada) || tirada.Date != DateTime.Today) PedirFoto(n, falta + Folga + FotoDepoisDeChegar);
                Falar($"Em {Rotulo(n)}{(certo ? "" : " (a câmera não confirmou)")}{(Sumiu(CenaDaLive(n)) ? $". A cena {CenaDaLive(n)} não existe mais no OBS." : "")}");
            }
        }

        // ---------- a live, pelo OBS ----------

        private int Folga => Folgas[Math.Max(0, Math.Min(2, _config.Obs?.Folga ?? 1))];
        private bool TemObs => _obs != null && _config.Obs != null && _estadoObs.Ligado;
        private bool PodeEsconder => TemObs && _config.Obs.Segura && FontesDaCamera().Length > 0;

        private bool Existe(string cena) => cena != null && TemObs && _estadoObs.Cenas.Any(c => c.Nome == cena);
        private bool Sumiu(string cena) => cena != null && TemObs && !Existe(cena);

        /// <summary>Sem saber o que há na cena, a câmera está nela.</summary>
        private bool MostraACamera(string cena) => _estadoObs.Cenas.FirstOrDefault(c => c.Nome == cena)?.Fontes.Intersect(FontesDaCamera()).Any() ?? true;

        /// <summary>A cena que cobre o giro. A escolhida deixa de servir se sumir do OBS ou passar a mostrar esta câmera.</summary>
        private string CoberturaEscolhida => Existe(_config.Obs?.Cobertura) && !MostraACamera(_config.Obs.Cobertura) ? _config.Obs.Cobertura : null;
        private string Cobertura => _config.Obs?.Cobre == true ? CoberturaEscolhida : null;

        private string CenaDaLive(int n) => CenaDe(n)?.Obs;

        private void LembrarDaLive(string cena, bool soALive)
        {
            string antes = _quadro.Ativa && _cenaNossa != null ? _cenaNossa : _estadoObs.NoAr;
            _cenaAntes = antes == cena ? null : antes;
            _cenaNossa = cena;
            _soALive = soALive;
        }

        /// <summary>Troca só a live. Com a câmera escondida no meio do caminho, a cena que mostra ela espera ela chegar.</summary>
        private void PorNaLive(string cena)
        {
            if (_quadro.Ativa) _cenaPedida = cena;
            bool espera = _quadro.Ativa && MostraACamera(cena);
            if (!espera) _obs.Mostrar(cena);
            Falar(espera ? $"{cena} entra quando a câmera chegar" : "No ar: " + cena);
        }

        private string[] FontesDaCamera()
        {
            string escolhida = _config.Obs?.Fonte;
            return escolhida != null && _estadoObs.Fontes.Any(f => f.Nome == escolhida) ? new[] { escolhida } : AcharFontes();
        }

        /// <summary>A câmera deste programa dentro do OBS: o mesmo aparelho, o mesmo modelo, o mesmo nome ou a única que existe lá.</summary>
        private string[] AcharFontes()
        {
            var jeitos = new Func<FonteObs, bool>[]
            {
                f => string.Equals("usb:" + f.Aparelho.Caminho, _camera.Id, StringComparison.OrdinalIgnoreCase),
                f => f.Aparelho.Fisica && f.Aparelho.Chave == Chave,
                f => !string.IsNullOrEmpty(f.Aparelho.Nome) && f.Aparelho.Nome == _camera.Nome,
                f => _estadoObs.Fontes.Length == 1
            };
            return jeitos.Select(j => _estadoObs.Fontes.Where(j).Select(f => f.Nome).ToArray()).FirstOrDefault(n => n.Length > 0) ?? new string[0];
        }

        private void LigarObs(string senha, int porta)
        {
            if (_obs == null) return;
            senha = (senha ?? "").Trim();
            _config.Obs = _config.Obs ?? new ConfigObs();
            _config.Obs.Senha = Cofre.Fechar(senha);
            _config.Obs.Porta = porta > 0 && porta < 65536 ? porta : ConfigObs.PortaPadrao;
            LembrarConfig();
            _estadoObs = new EstadoObs();
            _ligandoObs = true;
            Falar("Ligando ao OBS…");
            _obs.Ligar(senha, _config.Obs.Porta);
        }

        private void MudarObs(AcaoPainel a)
        {
            if (_config.Obs == null) return;
            switch (a.A)
            {
                case "obsDesligar":
                    _quadro.Largar();
                    _config.Obs = null;
                    _estadoObs = new EstadoObs();
                    _obs.Desligar();
                    Falar("OBS desligado do programa");
                    break;
                case "obsGiro":
                    _config.Obs.Segura = a.V != "giro";
                    _config.Obs.Cobre = a.V == "cena";
                    if (!_config.Obs.Segura) _quadro.Largar();
                    Falar(!_config.Obs.Segura ? "A live mostra a câmera girando" : !_config.Obs.Cobre ? "A imagem da live espera a câmera chegar"
                        : CoberturaEscolhida == null ? "Escolha a cena que fica no ar durante o giro" : $"Durante o giro, a live mostra {CoberturaEscolhida}");
                    break;
                case "obsCobertura":
                    if (!Existe(a.V) || MostraACamera(a.V)) return;
                    _config.Obs.Cobertura = a.V;
                    Falar($"Durante o giro, a live mostra {a.V}");
                    break;
                case "obsFonte":
                    if (_estadoObs.Fontes.All(f => f.Nome != a.V)) return;
                    _config.Obs.Fonte = AcharFontes().SequenceEqual(new[] { a.V }) ? null : a.V;
                    break;
                case "obsFolga": _config.Obs.Folga = Math.Max(0, Math.Min(2, a.N)); break;
                case "obsJunto":
                    _config.Obs.Junto = !_config.Obs.Junto;
                    Falar(_config.Obs.Junto ? "O OBS vai abrir junto com este programa" : "O OBS não abre mais sozinho");
                    break;
                case "obsTestar": Experimentar(); return;
            }
            LembrarConfig();
        }

        private void Experimentar()
        {
            if (!PodeEsconder || _quadro.Ativa) return;
            if (!MostraACamera(_estadoObs.NoAr)) { Falar("A câmera está fora do ar. Ponha ela no ar e experimente de novo."); return; }
            string cobertura = Cobertura;
            _cenaPedida = null;
            Falar((cobertura == null ? "Imagem parada" : cobertura + " no ar") + " por 2 segundos. Olhe no OBS.");
            _quadro.Partir(Experimentando, escondida =>
            {
                if (escondida) _quadro.Chegou(Experimentando, Experiencia, _relogio());
                else Falar(cobertura == null ? "O OBS não segurou a imagem" : "O OBS não trocou de cena");
            }, _relogio());
        }

        private void VoltouAoVivo(string destino)
        {
            if (destino == Experimentando) Falar(Cobertura == null ? "A imagem voltou ao vivo" : "A live voltou para a câmera");
        }

        private ObsPainel DesenharObs() => new ObsPainel
        {
            Configurado = _config.Obs != null,
            Ligado = _estadoObs.Ligado,
            Problema = _estadoObs.Problema,
            Fontes = _estadoObs.Fontes.Select(f => f.Nome).ToArray(),
            Usadas = FontesDaCamera(),
            Giro = _config.Obs?.Segura == false ? "giro" : _config.Obs?.Cobre == true ? "cena" : "parada",
            Cobertura = CoberturaEscolhida,
            Junto = _config.Obs?.Junto ?? false,
            Cenas = _estadoObs.Cenas.Select(c => c.Nome).ToArray(),
            Cobrem = _estadoObs.Cenas.Where(c => !MostraACamera(c.Nome)).Select(c => c.Nome).ToArray(),
            Folga = _config.Obs?.Folga ?? 1,
            Parada = _quadro.Ativa
        };

        // ---------- presets ----------

        private bool NaMemoria => Tem("memoria");
        private bool Tem(string capacidade) => _camera.Tem.Contains(capacidade);

        /// <summary>A câmera não faz isto por esta conexão. A tela mostra o cadeado e aqui nada acontece: nem pedido, nem frase.</summary>
        private bool Travada(string capacidade) => _camera.Conectada && !Tem(capacidade);

        private string Chave => _camera.Chave ?? _config.UltimaChave ?? "";

        private Posicao PosicaoDe(int n) =>
            _presets.Posicoes.TryGetValue(Chave, out Dictionary<string, Posicao> daCamera) && daCamera.TryGetValue(n.ToString(), out Posicao p) ? p : null;

        private bool SemPosicoes => Tem("presets") && !(_presets.Posicoes.TryGetValue(Chave, out Dictionary<string, Posicao> daCamera) && daCamera.Count > 0);

        /// <summary>A tecla já faz alguma coisa: leva a câmera ou troca a live.</summary>
        private bool Pronta(int n) => PosicaoDe(n) != null || Existe(CenaDaLive(n));

        private Cena CenaDe(int n) => _presets.Cenas.TryGetValue(n.ToString(), out Cena c) ? c : null;

        private string Rotulo(int n)
        {
            Cena c = CenaDe(n);
            return string.IsNullOrEmpty(c?.Nome) ? "tecla " + n : c.Nome;
        }

        /// <summary>Leva a câmera, troca a cena da live, ou as duas coisas juntas: depende do que a pessoa pôs na tecla.</summary>
        private void Ir(int n)
        {
            string pedida = CenaDaLive(n), cena = Existe(pedida) ? pedida : null;
            Posicao p = PosicaoDe(n);
            bool soALive = cena != null && (!_camera.Conectada || p == null || Travada("presets"));
            if (!soALive && !_camera.Conectada) { Falar(_camera.Problema ?? "A câmera não está conectada."); return; }
            if (!soALive && !NaMemoria && p == null)
            {
                Falar(Sumiu(pedida) ? $"A cena {pedida} não existe mais no OBS." : pedida != null ? $"{Rotulo(n)} troca a cena do OBS, e ele não está ligado."
                    : CenaDe(n) == null ? $"O {n} está livre. Mire a câmera, aperte Gravar e depois o {n}." : $"{Rotulo(n)} ainda sem posição. Mire a câmera, aperte Gravar e depois o {n}.");
                return;
            }
            LembrarDaLive(cena, soALive);
            if (soALive) PorNaLive(cena);
            else Partir(NaMemoria ? "memoria" : "ir", new Pedido { Tipo = NaMemoria ? "memoria" : "ir", Id = n.ToString(), N = NaMemoria ? n : 0, Posicao = NaMemoria ? null : p },
                $"Indo para {Rotulo(n)}…", cena, _atual == n && !_quadro.Ativa);
        }

        /// <summary>O Gravar fica aceso até vir o número da cena. Apertar de novo desiste.</summary>
        private void TrocarGravar()
        {
            if (Travada("presets")) return;
            if (_gravando) { DesistirDeGravar(); return; }
            if (!_camera.Conectada) { Falar("Sem câmera conectada não dá para gravar."); return; }
            if (_editando) Editar(false);
            _gravando = true;
            Falar("Gravar em qual número?");
        }

        /// <summary>Esquecido aceso, o próximo número trocaria uma cena boa sem querer. Mexer na câmera conta como estar usando.</summary>
        private void AdiarGravar() => _gravarAte = _relogio() + GravarEsquecido;

        private void DesistirDeGravar()
        {
            _gravando = false;
            Falar("Nada foi gravado");
        }

        private void PedirGravacao(int n)
        {
            if (!_camera.Conectada) { Falar("Sem câmera conectada não dá para gravar."); return; }
            string id = "gravar " + n;
            _motor(NaMemoria ? new Pedido { Tipo = "memoria", Id = id, N = n, Liga = true } : new Pedido { Tipo = "ler", Id = id });
        }

        private void Gravar(int n, Posicao posicao)
        {
            bool naMemoria = posicao == null;
            if (!naMemoria && posicao.Pan == null && posicao.Tilt == null) { Falar("A câmera não informa a posição agora. Tente de novo."); return; }
            Cena cenaAntes = CenaDe(n);
            Posicao antes = PosicaoDe(n);
            int? atualAntes = _atual;
            if (cenaAntes == null) _presets.Cenas[n.ToString()] = new Cena { Nome = "Cena " + n };
            GuardarPosicao(n, posicao ?? new Posicao()); // na memória da câmera, aqui fica só a lembrança de que foi gravada
            _atual = n;
            LembrarPresets(0);
            EsquecerFoto(n); // a de antes mostra outro lugar
            PedirFoto(n, FotoDepoisDeGravar);
            Falar($"Gravado no {n}: {Rotulo(n)}");
            PodeDesfazer(n, naMemoria ? (Action)null : () =>
            {
                if (cenaAntes == null) _presets.Cenas.Remove(n.ToString());
                GuardarPosicao(n, antes);
                _atual = atualAntes == n ? null : atualAntes;
                EsquecerFoto(n);
                LembrarPresets(0);
                Falar("Gravação desfeita");
            });
        }

        private void PodeDesfazer(int n, Action desfazer)
        {
            _desfazer = desfazer;
            _desfazerDe = n;
            _desfazerAte = _relogio() + DesfazerVale;
        }

        private void GuardarPosicao(int n, Posicao posicao)
        {
            if (!_presets.Posicoes.TryGetValue(Chave, out Dictionary<string, Posicao> daCamera))
                _presets.Posicoes[Chave] = daCamera = new Dictionary<string, Posicao>();
            if (posicao == null) daCamera.Remove(n.ToString());
            else daCamera[n.ToString()] = posicao;
        }

        // ---------- a foto de cada cena ----------

        private string NomeDaFoto(int n) => string.Concat((Chave + "-" + n).Select(c => char.IsLetterOrDigit(c) ? c : '-'));
        private string FotoDe(int n) => _fotos.TryGetValue(NomeDaFoto(n), out DateTime tirada) ? NomeDaFoto(n) + "?" + tirada.Ticks : null;

        private void PedirFoto(int n, int espera)
        {
            _fotografar = n;
            _fotografarEm = _relogio() + espera;
        }

        /// <summary>Só serve a foto com a câmera parada na cena e a imagem ao vivo. Se alguém mexeu nela antes, fica para a próxima vez.</summary>
        private void Fotografar(long agora)
        {
            if (_fotografar == null || agora < _fotografarEm) return;
            if (_quadro.Ativa) { _fotografarEm = agora + FotoDepoisDeAparecer; return; }
            int n = _fotografar.Value;
            _fotografar = null;
            string camera = TemObs ? FontesDaCamera().FirstOrDefault() : null;
            if (camera != null && _atual == n && !_movendo) _obs.Fotografar(camera, NomeDaFoto(n));
        }

        private void EsquecerFoto(int n)
        {
            if (!_fotos.Remove(NomeDaFoto(n))) return;
            try { _armazem.ApagarFoto(NomeDaFoto(n)); }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException) { }
        }

        private static Presets Sugeridos()
        {
            string[] nomes = { "Geral", "Púlpito", "Louvor", "Igreja", "Ceia", "Close", "Batismo", "Bateria", "Teclado" };
            var presets = new Presets();
            for (int i = 0; i < nomes.Length; i++) presets.Cenas[i.ToString()] = new Cena { Nome = nomes[i] };
            return presets;
        }

        // ---------- edição ----------

        private void Editar(bool abrir)
        {
            _editando = abrir;
            _gravando = false;
            _selecionada = null;
            if (!abrir) LembrarPresets(0, soSeMudou: true);
            Falar(abrir ? "Toque na tecla que quer mudar" : "Pronto, nomes guardados");
        }

        private void Selecionar(int n)
        {
            _selecionada = n;
            Falar($"Mudando a tecla {n}");
        }

        private void Mudar(Action<Cena> muda)
        {
            if (!_editando || _selecionada == null) return;
            string n = _selecionada.Value.ToString();
            if (!_presets.Cenas.TryGetValue(n, out Cena cena))
                _presets.Cenas[n] = cena = new Cena { Nome = "Cena " + n };
            muda(cena);
            _desfazer = null; // ele devolveria também o nome de antes
            LembrarPresets(EsperaDaDigitacao);
        }

        private void EscolherCena(string cena)
        {
            cena = string.IsNullOrEmpty(cena) ? null : cena;
            bool livre = _selecionada != null && CenaDe(_selecionada.Value) == null;
            if (cena == null ? livre : !Existe(cena)) return;
            Mudar(c =>
            {
                c.Obs = cena;
                if (livre) c.Nome = cena.Substring(0, Math.Min(TamanhoDoNome, cena.Length)).Trim();
            });
        }

        private void Apagar()
        {
            if (!_editando || _selecionada == null) return;
            int n = _selecionada.Value;
            Cena cena = CenaDe(n);
            Posicao posicao = PosicaoDe(n);
            if (cena == null) return;
            string rotulo = Rotulo(n);
            _presets.Cenas.Remove(n.ToString());
            GuardarPosicao(n, null);
            EsquecerFoto(n);
            if (_atual == n) _atual = null;
            LembrarPresets(0);
            Falar($"Tecla {n} liberada. Antes era {rotulo}.");
            PodeDesfazer(n, () =>
            {
                _presets.Cenas[n.ToString()] = cena;
                GuardarPosicao(n, posicao);
                LembrarPresets(0);
                Falar($"{rotulo} voltou para o {n}");
            });
        }

        // ---------- imagem, foco e funções ----------

        private void Pedir(string tipo, string id, int n = 0, bool liga = false) => _motor(new Pedido { Tipo = tipo, Id = id, N = n, Liga = liga });

        private void TrocarFoco()
        {
            if (Travada("focoAuto")) return;
            bool liga = _camera.FocoAuto != true;
            if (Tem("focoAuto")) Falar(liga ? "Foco automático" : "Foco travado nesta distância");
            Pedir("foco", null, 0, liga);
        }

        private void Focar(int sentido)
        {
            if (Travada("foco")) return;
            if (Tem("foco")) Falar(sentido < 0 ? "Foco na mão, mais perto" : "Foco na mão, mais longe");
            Pedir("focoPasso", null, sentido);
        }

        private void TrocarImagem()
        {
            if (Travada("imagem")) return;
            string qual = Imagens[(Array.IndexOf(Imagens, _camera.Imagem) + 1) % Imagens.Length];
            if (Tem("imagem"))
            {
                Falar("Imagem " + NomeDaImagem[qual]);
                _config.Imagem[Chave] = qual;
                LembrarConfig();
            }
            Pedir("imagem", qual);
        }

        private void TrocarFuncao(string qual)
        {
            if (Travada(qual)) return;
            bool ligado = qual == "seguir" ? _camera.Seguindo : qual == "menu" ? _camera.MenuAberto : qual == "dormir" && _camera.Dormindo;
            if (Tem(qual))
            {
                Falar(qual == "seguir" ? ligado ? "Parou de seguir" : "Seguindo a pessoa"
                    : qual == "menu" ? ligado ? "Menu fechado" : "Menu na imagem: use as setas, Enter confirma"
                    : qual == "dormir" ? ligado ? "Câmera acordando…" : "Câmera dormindo"
                    : "Recalibrando o motor…");
                if (qual == "seguir") _atual = null;
            }
            Pedir("funcao", char.ToUpperInvariant(qual[0]) + qual.Substring(1), 0, !ligado);
        }

        private void Ajustado(Evento e)
        {
            if (e.Id == "Brilho") Falar(e.N == 0 ? "Brilho normal" : $"Brilho {(e.N > 0 ? "+" : "")}{e.N}{(e.Certo ? "" : " (limite)")}");
            if (e.Id == "Contraluz") Falar(int.Parse(e.Texto) > 0 ? "Contraluz ligado" : "Contraluz desligado");
            if (e.Id != "Brilho" && e.Id != "Contraluz") return;
            if (!_config.Ajustes.TryGetValue(Chave, out Dictionary<string, int> daCamera)) _config.Ajustes[Chave] = daCamera = new Dictionary<string, int>();
            daCamera[e.Id] = int.Parse(e.Texto);
            LembrarConfig();
        }

        // ---------- câmera ----------

        private void MudouACamera(EstadoCamera nova)
        {
            EstadoCamera antes = _camera;
            _camera = nova;
            if (nova.Conectada) _quadro.Viajando(nova.Viajando, Folga, _relogio());
            else _quadro.Largar();
            if (nova.Conectada && (!antes.Conectada || antes.Chave != nova.Chave))
            {
                if (_config.UltimaChave != nova.Chave)
                {
                    _config.UltimaChave = nova.Chave;
                    _atual = null;
                    _desfazer = null; // a gravação era da outra câmera
                    LembrarConfig();
                }
                if (_armazem.Aviso == null || antes.Nome != null) Falar(!SemPosicoes ? $"{nova.Nome} conectada"
                    : NaMemoria ? "Por VISCA, as cenas ficam na memória da câmera. Aperte Gravar e depois o número."
                    : "Mire com as setas, aperte Gravar e depois o número da cena.");
                DevolverAjustes();
            }
            if (nova.PorPosicao != null && nova.PorPosicao != _config.PorPosicao.Contains(nova.Chave))
            {
                if (nova.PorPosicao == true) _config.PorPosicao.Add(nova.Chave);
                else _config.PorPosicao.Remove(nova.Chave);
                LembrarConfig();
            }
            AprenderJeito(nova);
            if (!nova.Conectada && antes.Conectada)
            {
                _atual = null;
                _destino = null;
                _teste = null;
                _gravando = false;
                EsquecerSegurada();
            }
            if (!nova.Conectada && (antes.Conectada || _mensagem == Procurando || _mensagem == Reconectando)) Falar(nova.Problema);
        }

        private void AprenderJeito(EstadoCamera nova)
        {
            if (nova.Jeito == null) return;
            _config.Jeitos.TryGetValue(nova.Chave, out JeitoDaCamera antes);
            bool Achou(string velho, string novo) => novo != null && novo != Movimentador.Nenhum && novo != velho;
            if (antes?.Giro == nova.Jeito.Giro && antes?.Zoom == nova.Jeito.Zoom) return;
            if (Achou(antes?.Giro, nova.Jeito.Giro)) Falar("Achei o comando: agora ela gira sem parar");
            if (Achou(antes?.Zoom, nova.Jeito.Zoom)) Falar("Achei o comando: agora dá zoom sem parar");
            _config.Jeitos[nova.Chave] = nova.Jeito;
            LembrarConfig();
        }

        private void DevolverAjustes()
        {
            if (_config.Ajustes.TryGetValue(Chave, out Dictionary<string, int> ajustes))
                foreach (KeyValuePair<string, int> a in ajustes) Pedir("ajustarPara", a.Key, a.Value);
            if (_config.Imagem.TryGetValue(Chave, out string imagem) && imagem != Imagens[0]) Pedir("imagem", imagem);
        }

        private void EscolherCamera(string id)
        {
            id = string.IsNullOrWhiteSpace(id) ? MotorCamera.Automatica : id.Trim();
            if (id.StartsWith(DaRede))
            {
                if (!FabricaCameras.RedeCerta(id.Substring(DaRede.Length))) { Falar(FabricaCameras.PedidoDeIp); return; }
                _config.Rede = id;
            }
            _config.Camera = id;
            _config.PorPosicao.Remove(Chave); // escolher de novo é o jeito de o programa reaprender como ela anda
            _config.Jeitos.Remove(Chave);
            _cameras = null;
            LembrarConfig();
            Falar(Procurando);
            AbrirCamera();
        }

        private string Trocados => _config.Trocados.TryGetValue(Chave, out string t) ? t : "";

        /// <summary>Câmera de cabeça para baixo no teto, ou com um eixo ao contrário: a seta volta a apontar para onde a imagem vai.</summary>
        private void Trocar(string eixo)
        {
            if (eixo != "x" && eixo != "y") return;
            string antes = Trocados;
            bool liga = !antes.Contains(eixo);
            _config.Trocados[Chave] = string.Concat(new[] { "x", "y" }.Where(e => e == eixo ? liga : antes.Contains(e)));
            LembrarConfig();
            Falar((eixo == "x" ? "Esquerda e direita " : "Cima e baixo ") + (liga ? "trocados" : "no normal"));
        }

        /// <summary>A lista vem do Windows, que não conhece a câmera da rede: ela entra pelo último endereço usado.</summary>
        private CameraDisponivel[] ComARede()
        {
            if (_cameras == null || _config.Rede == null) return _cameras;
            var rede = new CameraDisponivel { Id = _config.Rede, Nome = "VISCA em " + _config.Rede.Substring(DaRede.Length) };
            return _cameras.Where(c => c.Id != FabricaCameras.Simulada).Concat(new[] { rede }).Concat(_cameras.Where(c => c.Id == FabricaCameras.Simulada)).ToArray();
        }

        private void Testar()
        {
            if (!_camera.Conectada) { Falar(_camera.Problema ?? "A câmera não está conectada."); return; }
            _atual = null;
            _destino = null;
            _gravando = false;
            _quadro.Largar();
            _teste = new TestePainel { Rodando = true, Etapa = "Começando" };
            _motor(new Pedido { Tipo = "testar" });
        }

        private void MudouOTeste(Evento e)
        {
            if (e.Id == "cancelado") { _teste = null; Falar(e.Texto); return; }
            _teste = e.Certo
                ? new TestePainel { Progresso = 1, Relatorio = e.Texto }
                : new TestePainel { Rodando = true, Progresso = e.Progresso, Etapa = e.Texto };
            if (e.Certo) Falar("Teste pronto. Leia o resultado.");
        }

        // ---------- disco e tela ----------

        private void Encolher()
        {
            if (_teste?.Rodando == true) return;
            _config.Compacto = !_config.Compacto;
            if (_config.Compacto)
            {
                if (_editando) Editar(false);
                _teste = null;
            }
            LembrarConfig();
        }

        private void LembrarPresets(int espera, bool soSeMudou = false)
        {
            if (soSeMudou && _gravarPresetsEm == null) return;
            _gravarPresetsEm = _relogio() + espera;
            GravarPendentes(_relogio());
        }

        private void LembrarConfig() => _gravarConfigEm = _gravarConfigEm ?? _relogio() + 100;

        private void GravarPendentes(long agora)
        {
            if (_gravarPresetsEm <= agora) { _gravarPresetsEm = null; Guardar("presets", _presets); }
            if (_gravarConfigEm <= agora) { _gravarConfigEm = null; Guardar("config", _config); }
        }

        private void Guardar(string nome, object valor)
        {
            try { _armazem.Gravar(nome, valor); }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                Falar("Não consegui salvar no disco: " + e.Message);
            }
        }

        private void Falar(string texto) => _mensagem = texto;

        public EstadoPainel Estado() => new EstadoPainel
        {
            Modo = _modo,
            Editando = _editando,
            Selecionada = _selecionada,
            Gravando = _gravando,
            Velocidade = VelocidadeAgora,
            Mensagem = _mensagem,
            Desfazer = _desfazer == null ? (int?)null : _desfazerDe,
            Enchendo = _segurando == Nucleo.Tecla.Nenhuma ? null : _segurando.ToString(),
            Destino = _destino,
            Compacto = _config.Compacto,
            Fixa = _config.Fixa,
            Aviso = _aviso,
            VersaoNova = _versaoNova,
            Apertadas = _fisicas.Concat(_daTela).Distinct().OrderBy(t => t).Select(t => t.ToString()).ToArray(),
            Teclas = Enumerable.Range(0, 10).Select(Desenhar).ToArray(),
            Camera = _camera,
            Teste = _teste,
            Cameras = ComARede(),
            Escolhida = _config.Camera,
            Obs = DesenharObs(),
            Trocados = Trocados
        };

        private TeclaPainel Desenhar(int n)
        {
            Cena c = CenaDe(n);
            return new TeclaPainel
            {
                Nome = c?.Nome, Atual = _atual == n,
                Estado = c == null ? "livre" : Pronta(n) ? "pronta" : "vazia",
                Cena = c?.Obs, Sumiu = Sumiu(c?.Obs),
                NoAr = Existe(c?.Obs) && _estadoObs.NoAr == c.Obs && (_atual == n || PosicaoDe(n) == null),
                Foto = FotoDe(n)
            };
        }
    }
}
