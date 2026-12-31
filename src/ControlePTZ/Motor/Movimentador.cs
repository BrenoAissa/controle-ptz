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

        private sealed class EixoMovel
        {
            public Eixo Eixo;
            public double Intencao;
            public long Desde;
            public int Enviado;
            public bool Reenviar;
            public double Alvo;
            public int? AlvoEnviado;
            public int? Partida;
            public int Sentido;
        }

        private sealed class Viagem
        {
            public readonly Dictionary<Eixo, int> Destino = new Dictionary<Eixo, int>();
            public readonly Queue<Eixo> Fila = new Queue<Eixo>();
            public readonly Dictionary<Eixo, int?> Lido = new Dictionary<Eixo, int?>();
            public long ConferirEm, Limite;
            public int Paradas, Tentativas;
        }

        private readonly ICamera _camera;
        private readonly EixoMovel _pan = new EixoMovel { Eixo = Eixo.Pan };
        private readonly EixoMovel _tilt = new EixoMovel { Eixo = Eixo.Tilt };
        private Viagem _viagem;
        private double _zoom, _alvoZoom, _zoomNoInicio;
        private int? _zoomEnviado;
        private long _zoomQuando = Nunca;
        private int _nivelZoom;
        private long _pulsoZoomAte;
        private int _pulsoZoomSentido;
        private long _validade, _proximo, _repetirEm, _ultimoTick, _comecouAAndar, _conferirEm, _vigiarEm;
        private long _andouEm = Nunca;
        private double _fatorZoom = 1;
        private int _vez, _semNoticia;
        private bool _posicaoConfiavel, _mudouDeSentido;
        private int? _vigiaPan, _vigiaTilt;
        private int _insistencias;

        public Movimentador(ICamera camera) => _camera = camera;

        public bool Movendo => _pan.Intencao != 0 || _tilt.Intencao != 0 || _zoom != 0;

        /// <summary>A câmera anda por velocidade mas não conta onde parou; os presets só ficam certos andando por posição.</summary>
        public bool PorPosicao { get; private set; }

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

            _viagem = null;
            _validade = agora + SemConfirmacao;
            bool andava = _pan.Intencao != 0 || _tilt.Intencao != 0;
            bool anda = x != 0 || y != 0;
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
            _repetirEm = _vigiarEm = _conferirEm = 0;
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
            LargarZoomDaViagem();
            ZoomAtual(agora);
            DefinirAlvoZoom(ZoomDaFracao(faixa, fracao), agora);
        }

        public void Ir(Posicao destino, long agora)
        {
            if (Movendo) Parar(agora);
            _repetirEm = 0;
            _conferirEm = 0;
            _vigiarEm = 0;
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
            if (_conferirEm != 0 && agora >= _conferirEm) ConferirSeInformaPosicao();

            AvancarAlvos(segundos, agora);
            if (agora < _proximo) return;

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
            _conferirEm = 0;
            _vigiarEm = 0;
            _comecouAAndar = agora;
            _mudouDeSentido = false;
            _fatorZoom = CalcularFatorZoom(agora);
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                eixo.Sentido = 0;
                eixo.Partida = null;
                eixo.AlvoEnviado = null;
                if (FaixaDe(eixo.Eixo) == null) continue;
                bool porVelocidade = PorVelocidade(eixo.Eixo);
                if (porVelocidade && _posicaoConfiavel) continue;
                eixo.Partida = _camera.Ler(eixo.Eixo);
                if (porVelocidade) continue;
                eixo.Alvo = eixo.Partida ?? FaixaDe(eixo.Eixo).Padrao;
                eixo.AlvoEnviado = FaixaDe(eixo.Eixo).Ajustar(eixo.Alvo);
            }
        }

        private void MudarIntencao(EixoMovel eixo, double valor, long agora)
        {
            if (valor != 0)
            {
                int sentido = Math.Sign(valor);
                if (eixo.Sentido != 0 && eixo.Sentido != sentido) _mudouDeSentido = true;
                if (Math.Sign(eixo.Intencao) != sentido) eixo.Desde = agora;
                eixo.Sentido = sentido;
            }
            eixo.Intencao = valor;
        }

        private void PararEixos(long agora)
        {
            bool andava = _pan.Intencao != 0 || _tilt.Intencao != 0;
            _pan.Intencao = _tilt.Intencao = 0;
            if (andava && !_posicaoConfiavel && !PorPosicao && !_mudouDeSentido && agora - _comecouAAndar >= 300)
                _conferirEm = agora + 700;
            if (andava) Vigiar(agora);
            _repetirEm = agora + RepetirParada;
            MandarParada(agora);
        }

        private bool PodeVigiar => (PorVelocidade(Eixo.Pan) && FaixaDe(Eixo.Pan) != null) || (PorVelocidade(Eixo.Tilt) && FaixaDe(Eixo.Tilt) != null);

        private void Vigiar(long agora)
        {
            if (!PodeVigiar) return;
            _vigiaPan = _vigiaTilt = null;
            _insistencias = 0;
            _vigiarEm = agora + 450;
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
            if (!anda || ++_insistencias > 4) return;
            _vigiarEm = agora + 300;
            Contar(agora, () => _camera.InsistirParada());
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
                    eixo.Reenviar = false;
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
            if (!PorVelocidade(eixo.Eixo)) return AndarPorPosicao(eixo, agora);

            int nivel = Nivel(eixo, agora);
            if (nivel == eixo.Enviado && !eixo.Reenviar) return false;
            Contar(agora, () => _camera.Girar(eixo.Eixo, nivel));
            eixo.Enviado = nivel;
            eixo.Reenviar = false;

            // No USB, pan e tilt são um controle só: frear um eixo pode frear o outro junto.
            if (nivel == 0 && outro.Intencao != 0 && PorVelocidade(outro.Eixo))
            {
                int nivelOutro = Nivel(outro, agora);
                Contar(agora, () => _camera.Girar(outro.Eixo, nivelOutro));
                outro.Enviado = nivelOutro;
                outro.Reenviar = false;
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
            if (alvo == eixo.AlvoEnviado) return false;
            Contar(agora, () => _camera.Apontar(eixo.Eixo, alvo));
            eixo.AlvoEnviado = alvo;
            return true;
        }

        private void ConferirSeInformaPosicao()
        {
            _conferirEm = 0;
            bool mudou = false, deveriaMudar = false;
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                Faixa faixa = FaixaDe(eixo.Eixo);
                if (faixa == null || eixo.Sentido == 0 || eixo.Partida == null) continue;
                int? agoraEm = _camera.Ler(eixo.Eixo);
                if (agoraEm == null) continue;
                if (agoraEm != eixo.Partida) mudou = true;
                int folga = Math.Max(1, faixa.Passo);
                bool noLimite = eixo.Sentido > 0 ? eixo.Partida >= faixa.Max - folga : eixo.Partida <= faixa.Min + folga;
                if (!noLimite) deveriaMudar = true;
            }
            if (mudou) { _posicaoConfiavel = true; _semNoticia = 0; }
            else if (deveriaMudar && ++_semNoticia >= 2) PorPosicao = true;
        }

        // ---------- zoom ----------

        private void MudarZoom(double valor, long agora)
        {
            if (_zoom == 0 && valor != 0)
            {
                _alvoZoom = _zoomNoInicio = ZoomAtual(agora);
                _zoomQuando = agora;
            }
            if (_zoom != 0 && valor == 0)
            {
                _zoom = 0;
                CongelarZoom(agora);
            }
            _zoom = valor;
        }

        /// <summary>Se a lente ficou para trás do destino, ela para onde está em vez de continuar depois do dedo sair.</summary>
        private void CongelarZoom(long agora)
        {
            if (_camera.Recursos.Zoom == null)
            {
                if (_nivelZoom == 0) return;
                Contar(agora, () => _camera.Girar(Eixo.Zoom, 0));
                _nivelZoom = 0;
                return;
            }
            int? onde = _camera.Ler(Eixo.Zoom);
            if (onde == null || _zoomEnviado == null) return;
            bool noCaminho = _zoomEnviado > _zoomNoInicio
                ? onde > _zoomNoInicio && onde < _zoomEnviado
                : onde < _zoomNoInicio && onde > _zoomEnviado;
            if (!noCaminho) return;
            DefinirAlvoZoom(onde.Value, agora);
            Contar(agora, () => _camera.Apontar(Eixo.Zoom, onde.Value));
            _zoomEnviado = onde;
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
            if (_camera.Recursos.Zoom == null)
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
            if (_zoom != 0 && zoom != null)
            {
                DefinirAlvoZoom(zoom.Min > 0
                    ? _alvoZoom * Math.Exp(_zoom * segundos * Math.Log(zoom.Max / (double)zoom.Min) / SegundosDeZoomInteiro)
                    : _alvoZoom + _zoom * segundos * (zoom.Max - zoom.Min) / SegundosDeZoomInteiro, agora);
                if (_pan.Intencao != 0 || _tilt.Intencao != 0) _fatorZoom = CalcularFatorZoom(agora);
            }
            foreach (EixoMovel eixo in new[] { _pan, _tilt })
            {
                Faixa faixa = FaixaDe(eixo.Eixo);
                if (faixa == null || eixo.Intencao == 0 || PorVelocidade(eixo.Eixo)) continue;
                double porSegundo = (faixa.Max - faixa.Min) * 0.18 * _fatorZoom;
                eixo.Alvo = Math.Max(faixa.Min, Math.Min(faixa.Max, eixo.Alvo + eixo.Intencao * porSegundo * segundos));
            }
        }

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
