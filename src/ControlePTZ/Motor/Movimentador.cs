using System;
using System.Collections.Generic;

namespace ControlePTZ.Motor
{
    /// <summary>
    /// Transforma "estou segurando a seta" em comandos que a câmera aguenta.
    /// Quem segura precisa repetir <see cref="Mover"/>: sem repetição a câmera para sozinha.
    /// </summary>
    public sealed class Movimentador
    {
        /// <summary>Uma câmera estudada deixa de responder com 33 comandos por segundo e aguenta 17.</summary>
        private const int Intervalo = 60;
        private const int SemConfirmacao = 500;
        private const int RepetirParada = 200;
        /// <summary>Quanto uma queda pode levar para aparecer: pela rede, cabo solto não dá erro, só silêncio.</summary>
        private const int QuedaSilenciosa = 20000;
        private const long Nunca = long.MinValue / 2;

        /// <summary>O começo é mais lento: um toque curto vira ajuste fino.</summary>
        private const int Rampa = 350;
        private const double InicioDaRampa = 0.4;

        /// <summary>Câmera de uma velocidade só: devagar vira andar um pouco e esperar.</summary>
        private const int PeriodoDoPulso = 600, PulsoMinimo = 110;
        private const double LimiteDoPulso = 0.2;

        private const double SegundosDeZoomInteiro = 3.0;
        private const double PassoDoScroll = 1.07;
        private const int ZoomRecente = 1500;
        /// <summary>De quanto em quanto tempo se olha a lente, por quanto tempo antes de confiar na conta, e a idade que a leitura pode ter.</summary>
        private const int OlharLente = 150, LenteConhecida = 450;
        private const double LeituraVelha = 0.5;

        /// <summary>
        /// Quanto é preciso mandar andar antes de estranhar que a posição não mudou. O esforço é a fração da
        /// velocidade máxima ao quadrado, vezes os segundos: devagar, a câmera demora a completar um grau.
        /// </summary>
        private const double TempoParaDuvidar = 0.6, EsforcoParaDuvidar = 0.05, PassosParaDuvidar = 3;
        private const int EsperaDaDuvida = 250, EsperaAoSoltar = 700;
        /// <summary>Depois de tantas vezes vendo a câmera andar, não se confere mais.</summary>
        private const int ProvasQueBastam = 3;
        /// <summary>A seta mais leve do teclado vale 0,08. Abaixo disto é a mão tremendo no círculo.</summary>
        private const double ForcaDeTecla = 0.07;
        /// <summary>Interrompida no meio de uma cena, a câmera ainda pode estar terminando o caminho.</summary>
        private const int RestoDaViagem = 4000;

        /// <summary>
        /// Por posição, há câmera que faz de cada ordem um movimento completo, com arranque e freada, e só olha a seguinte quando acaba
        /// (medido em vídeo na HCSTVCON HC-HK10UH). Um grau leva 114 ms, e o tempo cresce com a raiz da distância. Mandando antes da hora,
        /// as ordens se acumulam e o giro sai em lances. Aqui os passos são curtos, e cada um espera o anterior acabar.
        /// </summary>
        private const double TempoDeUmPasso = 114, MaiorPasso = 8, CurvaDoPasso = 1.32;

        /// <summary>
        /// Andar por posição nunca é tão liso quanto girar. Com a tecla segurada, experimenta um comando de girar por vez, e só fica com ele
        /// se a câmera passar do último destino pedido e depois obedecer à parada.
        /// </summary>
        private const double ForcaDaExperiencia = 0.15;
        private const int GestoLongo = 700, TempoDaExperiencia = 500, EntreOlhadas = 100, EntreExperiencias = 1500, EspacoLivre = 12;
        /// <summary>A câmera pode demorar a reagir ao comando experimentado: por este tempo, soltar a tecla pede mais atenção.</summary>
        private const int RestoDaExperiencia = 3000, VigiaLonga = 2000, InsistenciasNaParada = 5;

        private sealed class EixoMovel
        {
            public Eixo Eixo;
            public double Intencao;
            public long Desde;
            public int Enviado;
            public double Alvo;
            public int? AlvoEnviado;
            /// <summary>Por posição, a hora em que o passo anterior acaba.</summary>
            public long LivreEm;

            /// <summary>Última posição lida, e o que se mandou andar desde então.</summary>
            public int? Marco;
            public double Esforco, Tempo;
            public int Provas;
            /// <summary>Valor em que a leitura empacou enquanto o outro eixo mostrava que a câmera obedece.</summary>
            public int? Preso;

            public bool FaltaProva => Preso == null && Provas < ProvasQueBastam && Marco != null && Esforco > 0;
            public bool JaDeviaTerAndado => FaltaProva && Esforco >= EsforcoParaDuvidar && Tempo >= TempoParaDuvidar;
            public void Zerar(int? marco) { Marco = marco; Esforco = Tempo = 0; }
        }

        private sealed class Viagem
        {
            public readonly Dictionary<Eixo, int> Destino = new Dictionary<Eixo, int>();
            public readonly Queue<Eixo> Fila = new Queue<Eixo>();
            public readonly Dictionary<Eixo, int?> Lido = new Dictionary<Eixo, int?>();
            public long ConferirEm, Limite;
            public int Paradas, Tentativas;
        }

        private sealed class Experiencia
        {
            public Eixo Eixo;
            public int Sentido;
            /// <summary>O último destino pedido por posição, na medida do eixo. Só quem obedece ao comando novo passa dele.</summary>
            public double Marca, Prova;
            public long Ate, OlharEm;
            public bool Parada;
            /// <summary>Onde ela estava logo depois da ordem de parar.</summary>
            public double? Parou;
            /// <summary>A leitura anterior. Depois da parada ninguém dá ordem, então qualquer mudança é ela andando sozinha.</summary>
            public double? Antes;
            public int Insistencias;
        }

        private readonly ICamera _camera;
        private readonly EixoMovel _pan = new EixoMovel { Eixo = Eixo.Pan };
        private readonly EixoMovel _tilt = new EixoMovel { Eixo = Eixo.Tilt };
        private Viagem _viagem;
        private double _zoom, _alvoZoom;
        private int? _zoomEnviado;
        private long _zoomQuando = Nunca;
        /// <summary>O que a lente mostrou neste toque: a primeira mudança, a última, e quando cada uma foi vista.</summary>
        private int? _lenteLida;
        private int _lenteDe;
        private long _lenteDesde, _lenteAte, _olharEm;
        private int _nivelZoom;
        private long _pulsoZoomAte;
        private int _pulsoZoomSentido;
        private long _validade, _proximo, _repetirEm, _ultimoTick, _conferirEm, _vigiarEm, _provasDesde;
        private long _andouEm = Nunca;
        private double _fatorZoom = 1;
        private int _vez, _releituras;
        /// <summary>Parou no meio do toque para ver se a câmera saiu do lugar.</summary>
        private bool _emDuvida;
        private bool _marcado, _giroFalhou, _posicaoFalhou;
        /// <summary>A posição lida com a câmera andando muda junto com ela; em algumas, só muda depois de parar.</summary>
        private bool _contaAndando, _soContaParada;
        private int? _vigiaPan, _vigiaTilt;
        private int _insistencias;
        private Experiencia _experiencia;
        private long _experimentarEm, _zoomDesde, _vigiarAte;
        private long _experimentouEm = Nunca;
        private string _giroAprovado, _zoomAprovado;
        private int _girosTentados, _zoomsTentados;
        private bool _semOutroGiro, _semOutroZoom;
        /// <summary>Com a tecla segurada, a lente anda com o comando de zoom contínuo, e não de valor em valor.</summary>
        private bool _lenteGira;
        private long _lenteEm;
        private double? _lenteVista;
        private int _lenteOlhadas;

        public Movimentador(ICamera camera) => _camera = camera;

        public bool Movendo => _pan.Intencao != 0 || _tilt.Intencao != 0 || _zoom != 0;

        /// <summary>
        /// A câmera tem comando de girar, mas a posição não muda com ele: as setas passam a mandar "vá para tal posição".
        /// </summary>
        public bool PorPosicao { get; private set; }

        /// <summary>Como a câmera mostrou que anda: por posição ou com o comando de girar. Nulo enquanto ela não andou.</summary>
        public bool? AndaPorPosicao => _pan.Provas > 0 || _tilt.Provas > 0 ? PorPosicao : (bool?)null;

        /// <summary>A câmera aceitou as ordens de todos os jeitos e não saiu do lugar.</summary>
        public bool Desobedeceu { get; private set; }

        /// <summary>O jeito que já funcionou com esta câmera em outro dia.</summary>
        public void Preferir(bool porPosicao) => PorPosicao = porPosicao && (FaixaDe(Eixo.Pan) != null || FaixaDe(Eixo.Tilt) != null);

        public const string Nenhum = "nenhum";

        /// <summary>O comando que fez a câmera girar sem parar a cada passo. <see cref="Nenhum"/> depois de tentar todos, nulo enquanto não se sabe.</summary>
        public string GiroQueAnda => _giroAprovado ?? (_semOutroGiro && _girosTentados > 0 ? Nenhum : null);
        public string ZoomQueAnda => _zoomAprovado ?? (_semOutroZoom && _zoomsTentados > 0 ? Nenhum : null);

        /// <summary>Ainda há comando para experimentar com a tecla segurada.</summary>
        public bool FaltaTentarGiro => PorPosicao && !_semOutroGiro && (Velocidade(Eixo.Pan) > 0 || Velocidade(Eixo.Tilt) > 0);
        public bool FaltaTentarZoom => !_lenteGira && !_semOutroZoom && _camera.Recursos.Zoom != null && _camera.Recursos.VelocidadeZoom > 0;

        /// <summary>No teste da câmera não há culto para atrapalhar: as experiências vêm uma atrás da outra.</summary>
        public bool ComPressa { get; set; }

        /// <summary>O que se descobriu em outro dia.</summary>
        public void Lembrar(string giro, string zoom)
        {
            if (giro == Nenhum) { _semOutroGiro = true; _girosTentados = 1; }
            else if (!string.IsNullOrEmpty(giro))
            {
                _camera.Giro = _giroAprovado = giro;
                PorPosicao = false;
            }
            if (zoom == Nenhum) { _semOutroZoom = true; _zoomsTentados = 1; }
            else if (!string.IsNullOrEmpty(zoom))
            {
                _camera.GiroDoZoom = _zoomAprovado = zoom;
                _lenteGira = true;
            }
        }

        public bool Viajando => _viagem != null;

        /// <summary>Falso quando a última viagem terminou sem a câmera confirmar o destino.</summary>
        public bool ChegouCerto { get; private set; } = true;

        public void Mover(double x, double y, double zoom, long agora)
        {
            x = Limitar(x); y = Limitar(y); zoom = Limitar(zoom);
            if (x == 0 && y == 0 && zoom == 0)
            {
                if (Movendo) Parar(agora);
                return;
            }

            if (_viagem != null) EsquecerMarcos(agora + RestoDaViagem);
            _viagem = null;
            _validade = agora + SemConfirmacao;
            bool andava = _pan.Intencao != 0 || _tilt.Intencao != 0;
            bool anda = x != 0 || y != 0;
            if (_experiencia != null && !_experiencia.Parada && Math.Sign(_experiencia.Eixo == Eixo.Pan ? x : _experiencia.Eixo == Eixo.Tilt ? y : zoom) != _experiencia.Sentido)
                PararExperiencia(agora);
            if (anda && !andava) ComecarAAndar(agora);
            if (!anda && andava) PararEixos(agora);
            else
            {
                MudarIntencao(_pan, x, agora);
                MudarIntencao(_tilt, y, agora);
            }
            MudarZoom(zoom, agora);
        }

        public void Parar(long agora)
        {
            bool viajava = _viagem != null;
            _viagem = null;
            MudarZoom(0, agora);
            _pulsoZoomAte = 0;
            if (viajava && !PorVelocidade(Eixo.Pan) && !PorVelocidade(Eixo.Tilt))
            {
                foreach (Eixo eixo in new[] { Eixo.Pan, Eixo.Tilt })
                {
                    int? onde = FaixaDe(eixo) == null ? null : _camera.Ler(eixo);
                    if (onde != null) Contar(agora, () => _camera.Apontar(eixo, onde.Value));
                }
            }
            PararEixos(agora);
        }

        /// <summary>A câmera tinha ordem de andar há pouco. Se ela deixou de responder, a parada pode ter se perdido.</summary>
        public bool AndouHaPouco(long agora) => agora - _andouEm < QuedaSilenciosa;

        /// <summary>Para uma câmera que pode ter ficado andando. Não dá para saber o que anda, então para tudo.</summary>
        public void PararDeVez(long agora)
        {
            if (_camera.Recursos.Zoom == null && _camera.Recursos.VelocidadeZoom > 0) Contar(agora, () => _camera.Girar(Eixo.Zoom, 0));
            PararEixos(agora);
            Vigiar(agora);
        }

        /// <summary>
        /// A câmera vai andar por conta própria (memória, centro, seguir pessoa): nenhuma parada atrasada pode cortar esse caminho.
        /// </summary>
        public void Entregar(long agora)
        {
            if (Movendo || Viajando) Parar(agora);
            LargarExperiencia(agora);
            _repetirEm = _vigiarEm = _lenteEm = 0;
            EsquecerMarcos(agora + RestoDaViagem);
            _andouEm = Nunca;
        }

        /// <summary>Cliques do scroll: positivos aproximam. Vários cliques se somam em um destino só.</summary>
        public void PassoZoom(int cliques, long agora)
        {
            if (cliques == 0) return;
            Faixa faixa = _camera.Recursos.Zoom;
            if (faixa == null)
            {
                if (_camera.Recursos.VelocidadeZoom == 0) return;
                _pulsoZoomSentido = Math.Sign(cliques);
                _pulsoZoomAte = Math.Max(agora, _pulsoZoomAte) + 120 * Math.Abs(cliques);
                return;
            }
            LargarExperiencia(agora);
            LargarZoomDaViagem();
            double atual = ZoomAtual(agora);
            DefinirAlvoZoom(faixa.Min > 0
                ? atual * Math.Pow(PassoDoScroll, cliques)
                : atual + cliques * (faixa.Max - faixa.Min) * Math.Log(PassoDoScroll) / Math.Log(20), agora);
        }

        /// <summary>Barra de zoom: 0 é aberto e 1 é o mais fechado.</summary>
        public void ZoomPara(double fracao, long agora)
        {
            Faixa faixa = _camera.Recursos.Zoom;
            if (faixa == null) return;
            LargarExperiencia(agora);
            LargarZoomDaViagem();
            ZoomAtual(agora);
            DefinirAlvoZoom(ZoomDaFracao(faixa, fracao), agora);
        }

        public void Ir(Posicao destino, long agora)
        {
            if (Movendo) Parar(agora);
            LargarExperiencia(agora);
            _repetirEm = 0;
            _vigiarEm = 0;
            _lenteEm = 0;
            EsquecerMarcos(0);
            _zoomQuando = Nunca;

            var viagem = new Viagem { Limite = agora + 25000 };
            Incluir(viagem, Eixo.Pan, destino.Pan);
            Incluir(viagem, Eixo.Tilt, destino.Tilt);
            Incluir(viagem, Eixo.Zoom, destino.Zoom);
            if (destino.FocoAutomatico == false) Incluir(viagem, Eixo.Foco, destino.Foco);
            _viagem = viagem;
        }

        public void Tick(long agora)
        {
            double segundos = _ultimoTick == 0 ? 0 : Math.Min(0.2, (agora - _ultimoTick) / 1000.0);
            _ultimoTick = agora;
            if (_pan.Enviado != 0 || _tilt.Enviado != 0 || _nivelZoom != 0) _andouEm = agora;

            if (Movendo && agora > _validade) Parar(agora);
            if (_repetirEm != 0 && agora >= _repetirEm)
            {
                _repetirEm = 0;
                MandarParada(agora);
            }
            if (_vigiarEm != 0 && agora >= _vigiarEm) VigiarParada(agora);
            if (_conferirEm != 0 && agora >= _conferirEm) ConferirParada(agora);
            if (_lenteEm != 0 && agora >= _lenteEm) ConferirLente(agora);

            if (_experiencia == null)
            {
                SomarEsforco(segundos, agora);
                OlharALente(agora);
                AvancarAlvos(segundos, agora);
            }
            if (agora < _proximo) return;
            if (Experimentar(agora)) return;
            if (ConferirAndando(agora)) return;

            if (_viagem != null && _viagem.Fila.Count > 0) { AvancarViagem(agora); return; }
            for (int i = 0; i < 3; i++)
            {
                int qual = (_vez + i) % 3;
                bool mandou = qual == 0 ? Andar(_pan, _tilt, agora) : qual == 1 ? Andar(_tilt, _pan, agora) : AndarZoom(agora);
                if (!mandou) continue;
                _vez = (qual + 1) % 3;
                return;
            }
            if (_viagem != null) AvancarViagem(agora);
        }

        public static double ZoomDaFracao(Faixa faixa, double fracao)
        {
            fracao = Math.Max(0, Math.Min(1, fracao));
            return faixa.Min > 0
                ? faixa.Min * Math.Pow(faixa.Max / (double)faixa.Min, fracao)
                : faixa.Min + fracao * (faixa.Max - faixa.Min);
        }

        public static double FracaoDoZoom(Faixa faixa, double valor)
        {
            if (faixa.Max <= faixa.Min) return 0;
            double fracao = faixa.Min > 0
                ? Math.Log(Math.Max(valor, faixa.Min) / faixa.Min) / Math.Log(faixa.Max / (double)faixa.Min)
                : (valor - faixa.Min) / (faixa.Max - faixa.Min);
            return Math.Max(0, Math.Min(1, fracao));
        }

        // ---------- pan e tilt ----------

        private void ComecarAAndar(long agora)
        {
            _repetirEm = 0;
            _vigiarEm = 0;
            if (!_emDuvida) _conferirEm = 0;
            _marcado = false;
            Desobedeceu = false;
            _fatorZoom = CalcularFatorZoom(agora);
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                eixo.AlvoEnviado = null;
                if (!PorVelocidade(eixo.Eixo)) PartirDeOndeEsta(eixo);
            }
        }

        private void PartirDeOndeEsta(EixoMovel eixo)
        {
            Faixa faixa = FaixaDe(eixo.Eixo);
            if (faixa == null) return;
            int? onde = _camera.Ler(eixo.Eixo);
            if (eixo.Preso == null || onde != eixo.Preso)
            {
                eixo.Preso = null;
                eixo.Alvo = onde ?? faixa.Padrao;
            }
            eixo.AlvoEnviado = faixa.Ajustar(eixo.Alvo);
        }

        private void MudarIntencao(EixoMovel eixo, double valor, long agora)
        {
            double antes = eixo.Intencao;
            bool virou = Math.Sign(antes) != Math.Sign(valor);
            bool vinhaFirme = antes != 0 && agora - eixo.Desde >= 500;
            if (virou && valor != 0) eixo.Desde = agora;
            eixo.Intencao = valor;
            // Por posição, meio passo de saída: assim o toque mais curto já leva ao próximo valor que a câmera aceita.
            if (antes == 0 && Math.Abs(valor) >= ForcaDeTecla && !PorVelocidade(eixo.Eixo))
                eixo.Alvo += Math.Sign(valor) * 0.51 * Math.Max(1, FaixaDe(eixo.Eixo)?.Passo ?? 1);
            if (virou && vinhaFirme) Frear(eixo, antes, agora);
        }

        private void PararEixos(long agora)
        {
            double pan = _pan.Intencao, tilt = _tilt.Intencao;
            bool andava = pan != 0 || tilt != 0;
            _pan.Intencao = _tilt.Intencao = 0;
            if (andava)
            {
                if (!_emDuvida && (_pan.FaltaProva || _tilt.FaltaProva)) { _conferirEm = agora + EsperaAoSoltar; _releituras = 0; }
                Vigiar(agora);
            }
            _repetirEm = agora + RepetirParada;
            MandarParada(agora);
            if (_experiencia != null)
            {
                if (!_experiencia.Parada && _experiencia.Eixo != Eixo.Zoom) PararExperiencia(agora);
                return; // o resultado sai daqui a pouco, com a câmera quieta
            }
            Frear(_pan, pan, agora);
            Frear(_tilt, tilt, agora);
        }

        /// <summary>
        /// Andando por posição, uma câmera lenta fica para trás do destino e continuaria muito depois do dedo sair.
        /// Só vale para quem conta a posição enquanto anda: nas outras, a leitura é velha e a câmera voltaria.
        /// </summary>
        private void Frear(EixoMovel eixo, double intencao, long agora)
        {
            Faixa faixa = FaixaDe(eixo.Eixo);
            if (intencao == 0 || !_contaAndando || faixa == null || eixo.AlvoEnviado == null || PorVelocidade(eixo.Eixo)) return;
            int? onde = _camera.Ler(eixo.Eixo);
            if (onde == null) return;
            int falta = eixo.AlvoEnviado.Value - onde.Value;
            if (Math.Abs(falta) <= 3 * Math.Max(1, faixa.Passo) + 0.7 * RitmoDe(Math.Abs(intencao), faixa)) return;
            int alvo = faixa.Ajustar(onde.Value + Math.Sign(falta) * Math.Max(1, faixa.Passo));
            Contar(agora, () => _camera.Apontar(eixo.Eixo, alvo));
            eixo.Alvo = alvo;
            eixo.AlvoEnviado = alvo;
        }

        // ---------- girar sem parar ----------

        /// <returns>Verdadeiro quando a vez é da experiência: nenhuma outra ordem sai.</returns>
        private bool Experimentar(long agora)
        {
            if (_experiencia == null && !ComecarExperiencia(agora)) return false;
            Experiencia e = _experiencia;
            if (e == null || agora < e.OlharEm) return true;
            e.OlharEm = agora + EntreOlhadas;
            double? onde = Medir(e.Eixo);
            bool passou = onde != null && (onde.Value - e.Marca) * e.Sentido >= e.Prova;
            if (!e.Parada)
            {
                e.Antes = onde;
                if (passou || agora >= e.Ate) PararExperiencia(agora);
                return true;
            }
            if (agora < e.Ate) return true;
            bool andou = onde != null && e.Antes != null && Math.Abs(onde.Value - e.Antes.Value) >= e.Prova / 2;
            e.Antes = onde;
            if (passou && e.Parou == null && e.Insistencias == 0)
            {
                e.Parou = onde;
                e.Ate = agora + EsperaDaParada(e.Eixo);
                return true;
            }
            bool parou = passou && e.Insistencias == 0 && Math.Abs(onde.Value - e.Parou.Value) < e.Prova;
            if (!parou && andou && e.Insistencias < InsistenciasNaParada)
            {
                Conter(e.Eixo, agora);
                if (++e.Insistencias > 1) Segurar(e.Eixo, agora);
                e.Ate = agora + EsperaDaParada(e.Eixo);
                return true;
            }
            _experiencia = null;
            if (parou) Aprovar(e.Eixo);
            else
            {
                _experimentarEm = agora + (ComPressa ? 200 : EntreExperiencias);
                RetomarPorPosicao(agora);
            }
            return true;
        }

        private bool ComecarExperiencia(long agora)
        {
            if (agora < _experimentarEm || _emDuvida || _viagem != null) return false;
            int longo = ComPressa ? 250 : GestoLongo;
            if (FaltaTentarGiro)
                foreach (EixoMovel eixo in new[] { _pan, _tilt })
                {
                    int maximo = Velocidade(eixo.Eixo), sentido = Math.Sign(eixo.Intencao);
                    if (Math.Abs(eixo.Intencao) < ForcaDaExperiencia || maximo == 0 || eixo.Provas == 0 || eixo.AlvoEnviado == null || agora - eixo.Desde < longo) continue;
                    Faixa faixa = FaixaDe(eixo.Eixo);
                    int passo = Math.Max(1, faixa.Passo);
                    if ((sentido > 0 ? faixa.Max - eixo.AlvoEnviado.Value : eixo.AlvoEnviado.Value - faixa.Min) < EspacoLivre * passo) continue;
                    if (!_camera.OutroGiro()) { _semOutroGiro = true; return false; }
                    _girosTentados++;
                    return Comecar(eixo.Eixo, sentido * Math.Max(Math.Abs(Nivel(eixo, agora)), (int)Math.Ceiling(maximo * 0.35)), eixo.AlvoEnviado.Value, 2 * passo, agora);
                }
            if (!FaltaTentarZoom || Math.Abs(_zoom) < ForcaDaExperiencia || _zoomEnviado == null || agora - _zoomDesde < longo) return false;
            double marca = FracaoDoZoom(_camera.Recursos.Zoom, _zoomEnviado.Value);
            if (_zoom > 0 ? marca > 0.85 : marca < 0.15) return false;
            if (!_camera.OutroZoom()) { _semOutroZoom = true; return false; }
            _zoomsTentados++;
            return Comecar(Eixo.Zoom, Math.Sign(_zoom) * Math.Max(1, (int)Math.Ceiling(Math.Max(0.35, Math.Abs(_zoom)) * _camera.Recursos.VelocidadeZoom)), marca, 0.02, agora);
        }

        private bool Comecar(Eixo eixo, int nivel, double marca, double prova, long agora)
        {
            _experimentouEm = agora;
            _experiencia = new Experiencia { Eixo = eixo, Sentido = Math.Sign(nivel), Marca = marca, Prova = prova, Ate = agora + TempoDaExperiencia, OlharEm = agora + EntreOlhadas };
            if (Mandou(eixo, nivel, agora)) return true;
            _experiencia = null; // o driver aceitou parar e recusou andar: não serve
            _experimentarEm = agora;
            return false;
        }

        private bool Mandou(Eixo eixo, int nivel, long agora)
        {
            try { Contar(agora, () => _camera.Girar(eixo, nivel)); return true; }
            catch (CameraException) { return false; }
        }

        private void PararExperiencia(long agora)
        {
            _experiencia.Parada = true;
            _experiencia.Ate = agora + EsperaDaParada(_experiencia.Eixo);
            _experiencia.OlharEm = _experiencia.Ate;
            Mandou(_experiencia.Eixo, 0, agora);
        }

        private static int EsperaDaParada(Eixo eixo) => eixo == Eixo.Zoom ? 300 : 200;

        /// <summary>Veio outra ordem no meio: nada se conclui.</summary>
        private void LargarExperiencia(long agora)
        {
            if (_experiencia == null) return;
            Experiencia e = _experiencia;
            _experiencia = null;
            Conter(e.Eixo, agora);
            _experimentarEm = agora + EntreExperiencias;
        }

        /// <summary>A parada vai por todos os comandos conhecidos: o experimentado pode ter feito a câmera andar e ignorar a dele.</summary>
        private void Conter(Eixo eixo, long agora)
        {
            try { Contar(agora, () => { if (eixo == Eixo.Zoom) _camera.PararLente(); else _camera.InsistirParada(); }); }
            catch (CameraException) { }
        }

        /// <summary>A posição do eixo, ou a fração do zoom, que vale igual em qualquer lente.</summary>
        private double? Medir(Eixo eixo)
        {
            int? onde = _camera.Ler(eixo);
            return onde == null ? (double?)null : eixo == Eixo.Zoom ? FracaoDoZoom(_camera.Recursos.Zoom, onde.Value) : onde.Value;
        }

        private void Aprovar(Eixo eixo)
        {
            if (eixo == Eixo.Zoom)
            {
                _zoomAprovado = _camera.GiroDoZoom;
                _lenteGira = true;
                _nivelZoom = 0;
                _zoomQuando = Nunca;
                return;
            }
            _giroAprovado = _camera.Giro;
            PorPosicao = _giroFalhou = _posicaoFalhou = false;
            foreach (EixoMovel movel in new[] { _pan, _tilt })
            {
                movel.Provas = movel.Eixo == eixo ? ProvasQueBastam : 0;
                movel.Preso = null;
                movel.Zerar(null);
                movel.AlvoEnviado = null;
                movel.Enviado = 0;
            }
            _marcado = false;
        }

        /// <summary>Ela aceitou andar e ignorou a parada. Apontar para onde ela está faz parar.</summary>
        private void Segurar(Eixo eixo, long agora)
        {
            int? onde = _camera.Ler(eixo);
            if (onde != null) Contar(agora, () => _camera.Apontar(eixo, onde.Value));
        }

        private void RetomarPorPosicao(long agora)
        {
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
                if (eixo.Intencao != 0 && !PorVelocidade(eixo.Eixo)) PartirDeOndeEsta(eixo);
            if (_zoom == 0) return;
            _zoomQuando = Nunca;
            DefinirAlvoZoom(ZoomAtual(agora), agora);
        }

        // ---------- a câmera saiu do lugar? ----------

        /// <summary>Há câmera que aceita a ordem de girar sem erro e fica parada. Só a posição que ela informa mostra isso.</summary>
        private void SomarEsforco(double segundos, long agora)
        {
            if (_emDuvida || agora < _provasDesde || (_pan.Intencao == 0 && _tilt.Intencao == 0)) return;
            if (!_marcado) Marcar();
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                if (eixo.Marco == null || eixo.Provas >= ProvasQueBastam) continue;
                Faixa faixa = FaixaDe(eixo.Eixo);
                bool gira = PorVelocidade(eixo.Eixo);
                double sentido = gira ? eixo.Enviado : eixo.Intencao;
                int folga = Math.Max(1, faixa.Passo);
                bool noLimite = sentido > 0 ? eixo.Marco >= faixa.Max - folga : eixo.Marco <= faixa.Min + folga;
                if (sentido == 0 || noLimite) continue;
                eixo.Tempo += segundos;
                if (gira)
                {
                    double parte = eixo.Enviado / (double)Velocidade(eixo.Eixo);
                    eixo.Esforco += parte * parte * segundos;
                }
                else if (eixo.AlvoEnviado != null)
                    eixo.Esforco = Math.Abs(eixo.AlvoEnviado.Value - eixo.Marco.Value) / (PassosParaDuvidar * folga) * EsforcoParaDuvidar;
            }
        }

        /// <summary>Lê de onde cada eixo sai. Se ele mudou desde a última leitura, é porque andou.</summary>
        private void Marcar()
        {
            _marcado = true;
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                if (eixo.Provas >= ProvasQueBastam || FaixaDe(eixo.Eixo) == null) continue;
                int? onde = _camera.Ler(eixo.Eixo);
                if (eixo.FaltaProva && onde != null && onde != eixo.Marco) Provar(eixo, onde);
                else if (onde != eixo.Marco) eixo.Zerar(onde);
            }
        }

        private void Provar(EixoMovel eixo, int? onde)
        {
            eixo.Provas++;
            eixo.Zerar(onde);
            Desobedeceu = false;
        }

        private void EsquecerMarcos(long provasDesde)
        {
            _pan.Zerar(null);
            _tilt.Zerar(null);
            _pan.Preso = _tilt.Preso = null;
            _emDuvida = _marcado = false;
            _conferirEm = 0;
            _provasDesde = provasDesde;
        }

        /// <returns>Verdadeiro quando usou a vez para conversar com a câmera.</returns>
        private bool ConferirAndando(long agora)
        {
            if (_emDuvida || _soContaParada || !(_pan.JaDeviaTerAndado || _tilt.JaDeviaTerAndado)) return false;
            bool parada = false, gira = PorVelocidade(Eixo.Pan) || PorVelocidade(Eixo.Tilt);
            Action olhar = () =>
            {
                foreach (EixoMovel eixo in new[] { _pan, _tilt })
                {
                    if (!eixo.JaDeviaTerAndado) continue;
                    int? onde = _camera.Ler(eixo.Eixo);
                    if (onde == null) eixo.Zerar(null);
                    else if (onde == eixo.Marco) parada = true;
                    else { _contaAndando = true; Provar(eixo, onde); }
                }
            };
            // Por posição, a leitura não toma a vez do próximo passo: o giro sairia com um soluço.
            if (gira) Contar(agora, olhar); else olhar();
            if (!parada) return gira;
            _emDuvida = true;
            _releituras = 0;
            _conferirEm = agora + EsperaDaDuvida;
            MandarParada(agora);
            return true;
        }

        /// <summary>Com a câmera parada há um instante, a posição que ela informa é a de verdade.</summary>
        private void ConferirParada(long agora)
        {
            _conferirEm = 0;
            bool continuaParada = false;
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                if (!eixo.FaltaProva) continue;
                int? onde = _camera.Ler(eixo.Eixo);
                if (onde == null) eixo.Zerar(null);
                else if (onde != eixo.Marco) { _soContaParada |= _emDuvida; Provar(eixo, onde); }
                else continuaParada |= eixo.JaDeviaTerAndado;
            }
            if (continuaParada && _releituras++ == 0) { _conferirEm = agora + EsperaDaDuvida; return; }
            if (continuaParada && !(PorPosicao && (_pan.Provas > 0 || _tilt.Provas > 0))) { TrocarDeJeito(agora); return; }
            // Um eixo já mostrou que ela obedece à posição, e no USB os dois são um controle só: a leitura do outro é que não serve.
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
                if (eixo.JaDeviaTerAndado) eixo.Preso = eixo.Marco;
            Retomar(agora);
        }

        private void Retomar(long agora)
        {
            _emDuvida = false;
            _pan.Desde = _tilt.Desde = agora;
        }

        /// <summary>Primeiro por posição, que é como o zoom e as cenas andam. Se nem isso mover a câmera, os outros comandos do driver.</summary>
        private void TrocarDeJeito(long agora)
        {
            bool temGiro = Velocidade(Eixo.Pan) > 0 || Velocidade(Eixo.Tilt) > 0;
            if (temGiro && !PorPosicao) { _giroFalhou = true; _giroAprovado = null; }
            else _posicaoFalhou = true;

            if (!_posicaoFalhou) PorPosicao = true;
            else if (temGiro && (!_giroFalhou || _camera.OutroGiro())) PorPosicao = _giroFalhou = false;
            else
            {
                PorPosicao = _giroFalhou = _posicaoFalhou = false;
                Desobedeceu = true;
            }

            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                eixo.Provas = 0;
                eixo.Preso = null;
                eixo.Zerar(eixo.Marco);
                if (!PorVelocidade(eixo.Eixo)) PartirDeOndeEsta(eixo);
            }
            Retomar(agora);
        }

        private bool PodeVigiar => _experimentouEm != Nunca || (PorVelocidade(Eixo.Pan) && FaixaDe(Eixo.Pan) != null) || (PorVelocidade(Eixo.Tilt) && FaixaDe(Eixo.Tilt) != null);

        private void Vigiar(long agora)
        {
            if (!PodeVigiar) return;
            _vigiaPan = _vigiaTilt = null;
            _insistencias = 0;
            _vigiarEm = agora + 450;
            _vigiarAte = agora - _experimentouEm < RestoDaExperiencia ? agora + VigiaLonga : 0;
        }

        /// <summary>Existe câmera que aceita o comando de parar e continua andando. Se a posição ainda muda, insiste de outro jeito.</summary>
        private void VigiarParada(long agora)
        {
            int? pan = FaixaDe(Eixo.Pan) == null ? null : _camera.Ler(Eixo.Pan);
            int? tilt = FaixaDe(Eixo.Tilt) == null ? null : _camera.Ler(Eixo.Tilt);
            bool primeira = _vigiaPan == null && _vigiaTilt == null;
            bool anda = Andou(_vigiaPan, pan, FaixaDe(Eixo.Pan)) || Andou(_vigiaTilt, tilt, FaixaDe(Eixo.Tilt));
            _vigiaPan = pan;
            _vigiaTilt = tilt;
            _vigiarEm = 0;
            if (primeira) { if (pan != null || tilt != null) _vigiarEm = agora + 300; return; }
            if (!anda && agora < _vigiarAte) _vigiarEm = agora + 300;
            if (!anda || ++_insistencias > 4) return;
            _vigiarEm = agora + 300;
            Contar(agora, () => _camera.InsistirParada());
            if (!PorPosicao || _insistencias < 2) return;
            Segurar(Eixo.Pan, agora);
            Segurar(Eixo.Tilt, agora);
        }

        private static bool Andou(int? antes, int? depois, Faixa faixa) =>
            antes != null && depois != null && Math.Abs(depois.Value - antes.Value) > Math.Max(1, faixa.Passo);

        private void MandarParada(long agora)
        {
            Exception falha = null;
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                if (!PorVelocidade(eixo.Eixo)) continue;
                try
                {
                    Contar(agora, () => _camera.Girar(eixo.Eixo, 0));
                    eixo.Enviado = 0;
                }
                catch (Exception e)
                {
                    falha = e;
                    _repetirEm = agora + RepetirParada;
                }
            }
            if (falha != null) throw falha;
        }

        private bool Andar(EixoMovel eixo, EixoMovel outro, long agora)
        {
            if (_emDuvida) return false;
            if (!PorVelocidade(eixo.Eixo)) return AndarPorPosicao(eixo, agora);

            int nivel = Nivel(eixo, agora);
            if (nivel == eixo.Enviado) return false;
            Contar(agora, () => _camera.Girar(eixo.Eixo, nivel));
            eixo.Enviado = nivel;

            // No USB, pan e tilt são um controle só: frear um eixo pode frear o outro junto.
            if (nivel == 0 && outro.Intencao != 0 && PorVelocidade(outro.Eixo))
            {
                int nivelOutro = Nivel(outro, agora);
                Contar(agora, () => _camera.Girar(outro.Eixo, nivelOutro));
                outro.Enviado = nivelOutro;
            }
            return true;
        }

        private int Nivel(EixoMovel eixo, long agora)
        {
            double intensidade = Math.Abs(eixo.Intencao);
            if (intensidade == 0) return 0;
            int sentido = Math.Sign(eixo.Intencao), maximo = Velocidade(eixo.Eixo);
            if (maximo == 1)
            {
                if (intensidade >= LimiteDoPulso) return sentido;
                long fase = (agora - eixo.Desde) % PeriodoDoPulso;
                return fase < Math.Max(PulsoMinimo, intensidade / LimiteDoPulso * PeriodoDoPulso) ? sentido : 0;
            }
            double rampa = InicioDaRampa + (1 - InicioDaRampa) * Math.Min(1.0, (agora - eixo.Desde) / (double)Rampa);
            int nivel = (int)Math.Round(intensidade * _fatorZoom * rampa * maximo, MidpointRounding.AwayFromZero);
            return sentido * Math.Max(1, Math.Min(maximo, nivel));
        }

        private bool AndarPorPosicao(EixoMovel eixo, long agora)
        {
            Faixa faixa = FaixaDe(eixo.Eixo);
            if (faixa == null || eixo.Intencao == 0) return false;
            int alvo = faixa.Ajustar(eixo.Alvo);
            if (alvo == eixo.AlvoEnviado || agora < eixo.LivreEm) return false;
            double passos = eixo.AlvoEnviado == null ? 1 : Math.Abs(alvo - eixo.AlvoEnviado.Value) / (double)Math.Max(1, faixa.Passo);
            Contar(agora, () => _camera.Apontar(eixo.Eixo, alvo));
            eixo.AlvoEnviado = alvo;
            eixo.LivreEm = agora + (long)(TempoDeUmPasso * Math.Sqrt(passos));
            return true;
        }

        /// <summary>Quantos dos menores passos da câmera vão em cada ordem. Quanto mais devagar, mais curto.</summary>
        private double PassosPorOrdem(double forca) => Math.Max(1, Math.Round(MaiorPasso * Math.Pow(forca * _fatorZoom, CurvaDoPasso)));

        /// <summary>A velocidade que sai desses passos, na unidade do eixo por segundo.</summary>
        private double RitmoDe(double forca, Faixa faixa) =>
            Math.Min(forca * PorSegundo, Math.Sqrt(PassosPorOrdem(forca)) * Math.Max(1, faixa.Passo) * 1000 / TempoDeUmPasso);

        // ---------- zoom ----------

        private void MudarZoom(double valor, long agora)
        {
            double antes = _zoom;
            if (antes == 0 && valor != 0 && !_lenteGira)
            {
                _alvoZoom = ZoomAtual(agora);
                _zoomQuando = agora;
            }
            if (Math.Sign(antes) != Math.Sign(valor))
            {
                _zoomDesde = agora;
                _lenteEm = 0;
                if (valor == 0) { _zoom = 0; FrearZoom(antes, agora); }
                _lenteLida = null;
                _lenteDesde = _lenteAte = _olharEm = 0;
            }
            _zoom = valor;
        }

        private void OlharALente(long agora)
        {
            if (_zoom == 0 || _camera.Recursos.Zoom == null || _lenteGira || agora < _olharEm) return;
            _olharEm = agora + OlharLente;
            int? onde = _camera.Ler(Eixo.Zoom);
            if (onde == null || onde == _lenteLida) return;
            if (_lenteLida != null)
            {
                if (_lenteDesde == 0) { _lenteDesde = agora; _lenteDe = onde.Value; }
                _lenteAte = agora;
            }
            _lenteLida = onde;
        }

        /// <summary>
        /// A lente que anda menos do que se pede fica para trás e continuaria depois do dedo sair: o destino passa a ser logo adiante dela.
        /// A posição lida pode estar atrasada. Mandar a lente para lá faria a imagem ir e voltar, por isso ela nunca recua,
        /// e quem acompanha o ritmo termina o caminho sozinha.
        /// </summary>
        private void FrearZoom(double forca, long agora)
        {
            if (_experiencia != null)
            {
                if (!_experiencia.Parada && _experiencia.Eixo == Eixo.Zoom) PararExperiencia(agora);
                return;
            }
            if (_camera.Recursos.Zoom == null || _lenteGira)
            {
                if (_nivelZoom == 0) return;
                Contar(agora, () => _camera.Girar(Eixo.Zoom, 0));
                _nivelZoom = 0;
                if (!_lenteGira) return;
                _zoomQuando = Nunca;
                _lenteVista = null;
                _lenteOlhadas = 0;
                _lenteEm = agora + RepetirParada;
                return;
            }
            if (_zoomEnviado == null || _lenteAte - _lenteDesde < LenteConhecida) return;
            Faixa faixa = _camera.Recursos.Zoom;
            double pedida = Math.Abs(forca) / SegundosDeZoomInteiro;
            double lente = Math.Abs(FracaoDoZoom(faixa, _lenteLida.Value) - FracaoDoZoom(faixa, _lenteDe)) * 1000 / (_lenteAte - _lenteDesde);
            int? onde = _camera.Ler(Eixo.Zoom);
            if (onde == null || lente > 0.85 * pedida) return;
            int alvo = faixa.Ajustar(ZoomDaFracao(faixa, FracaoDoZoom(faixa, onde.Value) + Math.Sign(forca) * lente * LeituraVelha));
            if ((_zoomEnviado.Value - alvo) * Math.Sign(forca) <= 0) return;
            DefinirAlvoZoom(alvo, agora);
            Contar(agora, () => _camera.Apontar(Eixo.Zoom, alvo));
            _zoomEnviado = alvo;
        }

        /// <summary>Repete a parada da lente e confere se ela obedeceu. Se não, o zoom volta a ir por posição.</summary>
        private void ConferirLente(long agora)
        {
            _lenteEm = 0;
            if (_zoom != 0 || _viagem != null || agora - _zoomQuando < ZoomRecente) return;
            if (_lenteOlhadas++ == 0)
            {
                Mandou(Eixo.Zoom, 0, agora);
                _lenteEm = agora + 300;
                return;
            }
            double? onde = Medir(Eixo.Zoom);
            if (_lenteVista == null) { _lenteVista = onde; _lenteEm = agora + 300; return; }
            if (onde == null || Math.Abs(onde.Value - _lenteVista.Value) < 0.015) return;
            _lenteGira = false;
            _zoomAprovado = null;
            Conter(Eixo.Zoom, agora);
            Segurar(Eixo.Zoom, agora);
        }

        private double ZoomAtual(long agora)
        {
            if (_camera.Recursos.Zoom == null) return 0;
            if (agora - _zoomQuando < ZoomRecente) return _alvoZoom;
            int onde = _camera.Ler(Eixo.Zoom) ?? _camera.Recursos.Zoom.Min;
            _zoomEnviado = onde;
            return onde;
        }

        private void DefinirAlvoZoom(double alvo, long agora)
        {
            Faixa faixa = _camera.Recursos.Zoom;
            _alvoZoom = Math.Max(faixa.Min, Math.Min(faixa.Max, alvo));
            _zoomQuando = agora;
        }

        private bool AndarZoom(long agora)
        {
            if (_camera.Recursos.Zoom == null || (_lenteGira && (_zoom != 0 || _nivelZoom != 0)))
            {
                int maximo = _camera.Recursos.VelocidadeZoom;
                if (maximo == 0) return false;
                double quero = _zoom != 0 ? _zoom : agora < _pulsoZoomAte ? 0.5 * _pulsoZoomSentido : 0;
                int nivel = quero == 0 ? 0 : Math.Sign(quero) * Math.Max(1, (int)Math.Round(Math.Abs(quero) * maximo));
                if (nivel == _nivelZoom) return false;
                Contar(agora, () => _camera.Girar(Eixo.Zoom, nivel));
                _nivelZoom = nivel;
                return true;
            }
            if (agora - _zoomQuando > ZoomRecente) return false;
            int alvo = _camera.Recursos.Zoom.Ajustar(_alvoZoom);
            if (alvo == _zoomEnviado) return false;
            Contar(agora, () => _camera.Apontar(Eixo.Zoom, alvo));
            _zoomEnviado = alvo;
            return true;
        }

        /// <summary>Com a lente fechada, o mesmo giro parece muito mais rápido na tela.</summary>
        private double CalcularFatorZoom(long agora)
        {
            Faixa faixa = _camera.Recursos.Zoom;
            if (faixa == null || faixa.Max <= faixa.Min) return 1;
            double aproximacao = faixa.Min > 0
                ? Math.Max(1, ZoomAtual(agora) / faixa.Min)
                : Math.Pow(20, FracaoDoZoom(faixa, ZoomAtual(agora)));
            return 1 / Math.Sqrt(aproximacao);
        }

        private void AvancarAlvos(double segundos, long agora)
        {
            Faixa zoom = _camera.Recursos.Zoom;
            if (_zoom != 0 && zoom != null && !_lenteGira)
            {
                DefinirAlvoZoom(zoom.Min > 0
                    ? _alvoZoom * Math.Exp(_zoom * segundos * Math.Log(zoom.Max / (double)zoom.Min) / SegundosDeZoomInteiro)
                    : _alvoZoom + _zoom * segundos * (zoom.Max - zoom.Min) / SegundosDeZoomInteiro, agora);
                if (_pan.Intencao != 0 || _tilt.Intencao != 0) _fatorZoom = CalcularFatorZoom(agora);
            }
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                Faixa faixa = FaixaDe(eixo.Eixo);
                if (_emDuvida || faixa == null || eixo.Intencao == 0 || PorVelocidade(eixo.Eixo)) continue;
                double alvo = eixo.Alvo + eixo.Intencao * PorSegundo * segundos, passo = (PassosPorOrdem(Math.Abs(eixo.Intencao)) + 0.49) * Math.Max(1, faixa.Passo);
                if (eixo.AlvoEnviado != null) alvo = Math.Max(eixo.AlvoEnviado.Value - passo, Math.Min(eixo.AlvoEnviado.Value + passo, alvo));
                eixo.Alvo = Math.Max(faixa.Min, Math.Min(faixa.Max, alvo));
            }
        }

        /// <summary>
        /// Os dois eixos vão no mesmo ritmo, medido pelo curso maior. O curso de cima para baixo é curto:
        /// medida por ele, a câmera quase não sobe.
        /// </summary>
        private double PorSegundo => Math.Max(Curso(Eixo.Pan), Curso(Eixo.Tilt)) * 0.18 * _fatorZoom;

        private double Curso(Eixo eixo) => FaixaDe(eixo) == null ? 0 : FaixaDe(eixo).Max - FaixaDe(eixo).Min;

        // ---------- viagem até um preset ----------

        private void Incluir(Viagem viagem, Eixo eixo, int? valor)
        {
            Faixa faixa = FaixaDe(eixo);
            if (faixa == null || valor == null) return;
            viagem.Destino[eixo] = faixa.Ajustar(valor.Value);
            viagem.Fila.Enqueue(eixo);
        }

        private void LargarZoomDaViagem()
        {
            if (_viagem == null) return;
            _viagem.Destino.Remove(Eixo.Zoom);
        }

        private void AvancarViagem(long agora)
        {
            Viagem v = _viagem;
            while (v.Fila.Count > 0)
            {
                Eixo eixo = v.Fila.Dequeue();
                if (!v.Destino.TryGetValue(eixo, out int alvo)) continue;
                Contar(agora, () => _camera.Apontar(eixo, alvo));
                v.ConferirEm = agora + 250;
                return;
            }
            if (agora < v.ConferirEm) return;
            v.ConferirEm = agora + 250;

            bool mudou = false;
            Eixo? errado = null;
            foreach (KeyValuePair<Eixo, int> destino in v.Destino)
            {
                int? lido = _camera.Ler(destino.Key);
                if (lido == null) continue;
                v.Lido.TryGetValue(destino.Key, out int? antes);
                if (antes != lido) mudou = true;
                v.Lido[destino.Key] = lido;
                if (Math.Abs(lido.Value - destino.Value) > Tolerancia(FaixaDe(destino.Key))) errado = errado ?? destino.Key;
            }
            if (errado == null) { Terminar(true); return; }
            if (agora > v.Limite) { Terminar(false); return; }
            if (mudou) { v.Paradas = 0; return; }
            if (++v.Paradas < 2) return;
            v.Paradas = 0;
            if (++v.Tentativas > 5) { Terminar(false); return; }
            Contar(agora, () => _camera.Apontar(errado.Value, v.Destino[errado.Value]));
        }

        private void Terminar(bool certo)
        {
            _viagem = null;
            ChegouCerto = certo;
        }

        internal static double Tolerancia(Faixa faixa) => Math.Max(Math.Max(1, faixa.Passo), (faixa.Max - faixa.Min) / 400.0);

        // ---------- apoio ----------

        /// <summary>Cada comando empurra o próximo, inclusive quando dois precisam sair juntos.</summary>
        private void Contar(long agora, Action comando)
        {
            _proximo = Math.Max(_proximo, agora) + Intervalo;
            comando();
        }

        private bool PorVelocidade(Eixo eixo) => !PorPosicao && Velocidade(eixo) > 0;

        private int Velocidade(Eixo eixo) => eixo == Eixo.Pan ? _camera.Recursos.VelocidadePan
            : eixo == Eixo.Tilt ? _camera.Recursos.VelocidadeTilt : _camera.Recursos.VelocidadeZoom;

        private Faixa FaixaDe(Eixo eixo) => _camera.Recursos.FaixaDe(eixo);

        private static double Limitar(double v) => double.IsNaN(v) ? 0 : Math.Max(-1, Math.Min(1, v));
    }
}
