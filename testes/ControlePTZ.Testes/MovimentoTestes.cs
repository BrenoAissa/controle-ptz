using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>Anota cada comando com a hora e repassa para a câmera simulada de verdade.</summary>
    internal class Gravadora : ICamera
    {
        internal sealed class Comando
        {
            public long Hora; public string Tipo; public Eixo Eixo; public int Valor;
            public override string ToString() => $"{Hora} {Tipo} {Eixo} {Valor}";
        }

        protected readonly ICamera Dentro;
        protected readonly Func<long> Agora;
        public readonly List<Comando> Comandos = new List<Comando>();

        public Gravadora(ICamera dentro, Func<long> agora) { Dentro = dentro; Agora = agora; }

        public string Nome => Dentro.Nome;
        public virtual Recursos Recursos => Dentro.Recursos;
        public virtual void Girar(Eixo eixo, int velocidade)
        {
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "girar", Eixo = eixo, Valor = velocidade });
            Dentro.Girar(eixo, velocidade);
        }
        public virtual void Apontar(Eixo eixo, int valor)
        {
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "apontar", Eixo = eixo, Valor = valor });
            Dentro.Apontar(eixo, valor);
        }
        public virtual int? Ler(Eixo eixo) => Dentro.Ler(eixo);
        public virtual bool OutroGiro() => Dentro.OutroGiro();
        public virtual string Giro { get => Dentro.Giro; set => Dentro.Giro = value; }
        public virtual bool OutroZoom() => Dentro.OutroZoom();
        public virtual string GiroDoZoom { get => Dentro.GiroDoZoom; set => Dentro.GiroDoZoom = value; }
        public virtual void FocoAutomatico(bool ligado) => Dentro.FocoAutomatico(ligado);
        public bool? LerFocoAutomatico() => Dentro.LerFocoAutomatico();
        public void Ajustar(Ajuste ajuste, int valor) => Dentro.Ajustar(ajuste, valor);
        public int? LerAjuste(Ajuste ajuste) => Dentro.LerAjuste(ajuste);
        public void Funcao(Funcao funcao, bool ligar) => Dentro.Funcao(funcao, ligar);
        public void Memoria(bool gravar, int numero) => Dentro.Memoria(gravar, numero);
        public void Centro() => Dentro.Centro();
        public virtual void PararLente() => Dentro.PararLente();
        public virtual void InsistirParada()
        {
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "insistir" });
            Dentro.InsistirParada();
        }
        public virtual bool Viva() => Dentro.Viva();
        public string Detalhes() => Dentro.Detalhes();
        public void Dispose() => Dentro.Dispose();

        public Comando[] Giros(Eixo eixo) => Comandos.Where(c => c.Tipo == "girar" && c.Eixo == eixo).ToArray();
        public Comando[] Destinos(Eixo eixo) => Comandos.Where(c => c.Tipo == "apontar" && c.Eixo == eixo).ToArray();
    }

    /// <summary>Medido em uma Logitech PTZ Pro 2 pelo projeto extolhim8: parar um eixo freia os dois.</summary>
    internal sealed class FreiaOsDoisEixos : Gravadora
    {
        public FreiaOsDoisEixos(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Girar(Eixo eixo, int velocidade)
        {
            base.Girar(eixo, velocidade);
            if (velocidade == 0) { Dentro.Girar(Eixo.Pan, 0); Dentro.Girar(Eixo.Tilt, 0); }
        }
    }

    /// <summary>Pan e tilt são um controle só no USB: apontar um eixo congela o outro onde ele estiver.</summary>
    internal sealed class EsqueceOOutroEixo : Gravadora
    {
        public EsqueceOOutroEixo(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Apontar(Eixo eixo, int valor)
        {
            if (eixo == Eixo.Tilt) Dentro.Apontar(Eixo.Pan, Dentro.Ler(Eixo.Pan).Value);
            if (eixo == Eixo.Pan) Dentro.Apontar(Eixo.Tilt, Dentro.Ler(Eixo.Tilt).Value);
            base.Apontar(eixo, valor);
        }
    }

    /// <summary>Anda por velocidade, mas continua informando a última posição pedida.</summary>
    internal sealed class NaoContaOndeEsta : Gravadora
    {
        private int _pan, _tilt;
        public NaoContaOndeEsta(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Apontar(Eixo eixo, int valor)
        {
            if (eixo == Eixo.Pan) _pan = valor;
            if (eixo == Eixo.Tilt) _tilt = valor;
            base.Apontar(eixo, valor);
        }
        public override int? Ler(Eixo eixo) => eixo == Eixo.Pan ? _pan : eixo == Eixo.Tilt ? _tilt : base.Ler(eixo);
    }

    /// <summary>Aceita o comando de parar e continua andando até alguém insistir de outro jeito.</summary>
    internal sealed class IgnoraAParada : Gravadora
    {
        private bool _entendeu;
        public IgnoraAParada(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Girar(Eixo eixo, int velocidade)
        {
            if (velocidade == 0 && !_entendeu) { Comandos.Add(new Comando { Hora = Agora(), Tipo = "girar", Eixo = eixo }); return; }
            base.Girar(eixo, velocidade);
        }
        public override void InsistirParada()
        {
            _entendeu = true;
            Dentro.Girar(Eixo.Pan, 0);
            Dentro.Girar(Eixo.Tilt, 0);
        }
    }

    /// <summary>
    /// Aceita a ordem de girar sem erro e não sai do lugar. Só obedece "vá para tal posição".
    /// Foi o que a câmera da igreja mostrou em 31/12/2026, e o que outras fazem desde o Windows 11 24H2.
    /// </summary>
    internal sealed class IgnoraOGiro : Gravadora
    {
        public IgnoraOGiro(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        /// <summary>Nem por posição ela anda.</summary>
        public bool NemPorPosicao;
        public override void Girar(Eixo eixo, int velocidade) => Comandos.Add(new Comando { Hora = Agora(), Tipo = "girar", Eixo = eixo, Valor = velocidade });
        public override void Apontar(Eixo eixo, int valor)
        {
            if (!NemPorPosicao || eixo == Eixo.Zoom) { base.Apontar(eixo, valor); return; }
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "apontar", Eixo = eixo, Valor = valor });
        }
    }

    /// <summary>Obedece à posição nos dois eixos, mas a altura que ela informa nunca muda.</summary>
    internal sealed class NaoContaAAltura : Gravadora
    {
        public NaoContaAAltura(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Girar(Eixo eixo, int velocidade) { }
        public override int? Ler(Eixo eixo) => eixo == Eixo.Tilt ? 0 : base.Ler(eixo);
        public int AlturaDeVerdade => Dentro.Ler(Eixo.Tilt).Value;
    }

    /// <summary>Ignora o giro e vai até a posição a 8 graus por segundo, bem menos do que a seta pede.</summary>
    internal sealed class ViajaDevagar : Gravadora
    {
        private double _pan;
        private int _destino;
        private long _visto;
        public ViajaDevagar(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Girar(Eixo eixo, int velocidade) { }
        public override void Apontar(Eixo eixo, int valor)
        {
            if (eixo != Eixo.Pan) { base.Apontar(eixo, valor); return; }
            Andar();
            _destino = valor;
        }
        public override int? Ler(Eixo eixo)
        {
            if (eixo != Eixo.Pan) return base.Ler(eixo);
            Andar();
            return (int)Math.Round(_pan);
        }
        private void Andar()
        {
            double passo = (Agora() - _visto) * 0.008, falta = _destino - _pan;
            _visto = Agora();
            _pan += Math.Abs(falta) <= passo ? falta : Math.Sign(falta) * passo;
        }
    }

    /// <summary>Gira de verdade, mas só conta onde está depois de parar.</summary>
    internal sealed class ContaDepoisDeParar : Gravadora
    {
        private readonly Dictionary<Eixo, int> _contado = new Dictionary<Eixo, int>();
        private readonly HashSet<Eixo> _girando = new HashSet<Eixo>();
        public ContaDepoisDeParar(ICamera dentro, Func<long> agora) : base(dentro, agora) { }
        public override void Girar(Eixo eixo, int velocidade)
        {
            _contado[eixo] = Dentro.Ler(eixo).Value;
            if (velocidade == 0) _girando.Remove(eixo); else _girando.Add(eixo);
            base.Girar(eixo, velocidade);
        }
        public override int? Ler(Eixo eixo) => _girando.Contains(eixo) ? _contado[eixo] : base.Ler(eixo);
    }

    /// <summary>
    /// Lente que leva tempo para andar e conta onde está com atraso. A faixa começa em zero, como a da câmera da igreja,
    /// em que o painel mostra o zoom em porcentagem.
    /// </summary>
    internal sealed class LenteLenta : Gravadora
    {
        public const int Curso = 10000;
        private readonly Recursos _recursos;
        private readonly double _passo;
        private readonly long _atraso;
        /// <summary>Onde a lente estava em cada milissegundo.</summary>
        private readonly List<double> _caminho = new List<double> { Curso / 2 };
        private double _destino = Curso / 2;

        /// <param name="porSegundo">Parte do curso que a lente anda em um segundo.</param>
        /// <param name="atraso">Idade da posição que ela informa, em milissegundos.</param>
        public LenteLenta(ICamera dentro, Func<long> agora, double porSegundo, int atraso) : base(dentro, agora)
        {
            _recursos = dentro.Recursos.Copia();
            _recursos.Zoom = new Faixa(0, Curso, 1, 0);
            _passo = porSegundo * Curso / 1000;
            _atraso = atraso;
        }

        public override Recursos Recursos => _recursos;

        public override void Apontar(Eixo eixo, int valor)
        {
            if (eixo != Eixo.Zoom) { base.Apontar(eixo, valor); return; }
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "apontar", Eixo = eixo, Valor = valor });
            Em(Agora());
            _destino = valor;
        }

        public override int? Ler(Eixo eixo) => eixo == Eixo.Zoom ? (int)Math.Round(Em(Agora() - _atraso)) : base.Ler(eixo);

        /// <summary>Onde a lente estava de verdade nessa hora.</summary>
        public double Em(long hora)
        {
            while (_caminho.Count <= Agora())
            {
                double onde = _caminho[_caminho.Count - 1], falta = _destino - onde;
                _caminho.Add(Math.Abs(falta) <= _passo ? _destino : onde + Math.Sign(falta) * _passo);
            }
            return _caminho[(int)Math.Max(0, hora)];
        }

        /// <summary>Quanto ela andou para o lado contrário desde essa hora, em partes do curso.</summary>
        public double Voltou(long desde, int sentido)
        {
            double longe = Em(desde) * sentido, voltou = 0;
            for (long hora = desde; hora <= Agora(); hora++)
            {
                longe = Math.Max(longe, Em(hora) * sentido);
                voltou = Math.Max(voltou, longe - Em(hora) * sentido);
            }
            return voltou / Curso;
        }
    }

    internal sealed class ComRecursos : Gravadora
    {
        private readonly Recursos _recursos;
        public ComRecursos(ICamera dentro, Func<long> agora, Action<Recursos> muda) : base(dentro, agora)
        {
            _recursos = dentro.Recursos.Copia();
            muda(_recursos);
        }
        public override Recursos Recursos => _recursos;
    }

    internal sealed class Bancada
    {
        public long Agora;
        public readonly Gravadora Camera;
        public readonly Movimentador Motor;

        public Bancada(Func<ICamera, Func<long>, Gravadora> monta = null)
        {
            var simulada = new CameraSimulada(() => Agora);
            Camera = monta == null ? new Gravadora(simulada, () => Agora) : monta(simulada, () => Agora);
            Motor = new Movimentador(Camera);
        }

        public void Esperar(long ms)
        {
            for (long fim = Agora + ms; Agora < fim;) { Agora += 10; Motor.Tick(Agora); }
        }

        public void Segurar(double x, double y, double zoom, long ms)
        {
            for (long fim = Agora + ms; Agora < fim;)
            {
                if (Agora % 100 == 0) Motor.Mover(x, y, zoom, Agora);
                Agora += 10;
                Motor.Tick(Agora);
            }
        }

        public void Soltar() => Motor.Parar(Agora);
        public int Pan => Camera.Ler(Eixo.Pan).Value;
        public int Tilt => Camera.Ler(Eixo.Tilt).Value;
        public int Zoom => Camera.Ler(Eixo.Zoom).Value;
    }

    public class MovimentoTestes
    {
        [Fact]
        public void Segurar_a_seta_move_e_soltar_para()
        {
            var b = new Bancada();
            b.Segurar(1, 0, 0, 1000);
            int aoSoltar = b.Pan;
            Assert.InRange(aoSoltar, 30, 70);

            b.Soltar();
            b.Esperar(2000);
            Assert.InRange(b.Pan, aoSoltar, aoSoltar + 1);
        }

        [Fact]
        public void Seta_para_a_direita_aumenta_o_pan_e_para_cima_aumenta_o_tilt()
        {
            var b = new Bancada();
            b.Segurar(1, 1, 0, 600);
            Assert.True(b.Pan > 5, $"pan {b.Pan}");
            Assert.True(b.Tilt > 5, $"tilt {b.Tilt}");
        }

        [Fact]
        public void Sem_confirmacao_a_camera_para_sozinha()
        {
            var b = new Bancada();
            b.Motor.Mover(1, 0, 0, b.Agora);
            b.Esperar(700);
            int parou = b.Pan;
            Assert.True(parou > 5);
            b.Esperar(3000);
            Assert.Equal(parou, b.Pan);
            Assert.False(b.Motor.Movendo);
        }

        [Fact]
        public void A_parada_e_mandada_nos_dois_eixos_e_repetida()
        {
            var b = new Bancada();
            b.Segurar(1, 0, 0, 500);
            b.Camera.Comandos.Clear();
            b.Soltar();
            Assert.Equal(0, Assert.Single(b.Camera.Giros(Eixo.Pan)).Valor);
            Assert.Equal(0, Assert.Single(b.Camera.Giros(Eixo.Tilt)).Valor);
            b.Esperar(400);
            Assert.Equal(new[] { 0, 0 }, b.Camera.Giros(Eixo.Pan).Select(c => c.Valor));
            Assert.Equal(new[] { 0, 0 }, b.Camera.Giros(Eixo.Tilt).Select(c => c.Valor));
        }

        [Fact]
        public void Se_a_camera_ignora_a_parada_insiste_ate_ela_parar()
        {
            var b = new Bancada((c, t) => new IgnoraAParada(c, t));
            b.Segurar(0.35, 0, 0, 600);
            b.Soltar();
            b.Esperar(1500);
            int parou = b.Pan;
            b.Esperar(1500);
            Assert.Equal(parou, b.Pan);
            Assert.InRange(parou, 1, 60);
        }

        [Fact]
        public void Camera_que_ficou_andando_e_ignora_a_parada_tambem_para_na_insistencia()
        {
            var b = new Bancada((dentro, agora) => new IgnoraAParada(dentro, agora));
            b.Camera.Girar(Eixo.Pan, 10); // ordem de outra conexão: este movimentador não sabe dela
            b.Motor.PararDeVez(b.Agora);
            b.Esperar(1200);
            int parou = b.Pan;
            b.Esperar(1500);
            Assert.Equal(parou, b.Pan);
            Assert.InRange(parou, 1, 60);
        }

        [Fact]
        public void Avisa_quando_chega_ao_preset()
        {
            var b = new Bancada();
            b.Motor.Ir(new Posicao { Pan = 40, Tilt = 10, Zoom = 300 }, b.Agora);
            b.Esperar(300);
            Assert.True(b.Motor.Viajando);
            b.Esperar(6000);
            Assert.False(b.Motor.Viajando);
            Assert.True(b.Motor.ChegouCerto);
        }

        [Fact]
        public void Nunca_manda_mais_de_17_comandos_por_segundo()
        {
            var b = new Bancada();
            b.Segurar(0.35, 0.35, 0.5, 4000);
            long[] horas = b.Camera.Comandos.Select(c => c.Hora).ToArray();
            int pico = horas.Max(h => horas.Count(o => o >= h && o < h + 1000));
            Assert.InRange(pico, 8, 17);
        }

        [Theory]
        [InlineData(1.0, 24)]
        [InlineData(0.35, 8)]
        [InlineData(0.04, 1)]
        [InlineData(-1.0, -24)]
        public void A_velocidade_vira_o_nivel_que_a_camera_entende(double x, int nivel)
        {
            var b = new Bancada();
            b.Segurar(x, 0, 0, 600);
            Assert.Equal(nivel, b.Camera.Giros(Eixo.Pan).Last().Valor);
        }

        [Fact]
        public void Com_o_zoom_fechado_a_mesma_seta_anda_mais_devagar()
        {
            var b = new Bancada();
            b.Camera.Apontar(Eixo.Zoom, 2000);
            b.Esperar(5000);
            b.Segurar(1, 0, 0, 600);
            Assert.InRange(b.Camera.Giros(Eixo.Pan).Last().Valor, 1, 8);
        }

        [Fact]
        public void Soltar_uma_seta_da_diagonal_nao_para_a_outra()
        {
            var b = new Bancada((c, t) => new FreiaOsDoisEixos(c, t));
            b.Segurar(1, 1, 0, 600);
            Assert.True(b.Pan > 5 && b.Tilt > 5, $"diagonal {b.Pan}/{b.Tilt}");

            b.Segurar(1, 0, 0, 200);
            int pan = b.Pan, tilt = b.Tilt;
            b.Segurar(1, 0, 0, 500);
            Assert.True(b.Pan > pan + 10, $"pan parou em {b.Pan}");
            Assert.Equal(tilt, b.Tilt);
        }

        [Fact]
        public void Camera_de_uma_velocidade_anda_em_pulsos_para_ir_devagar()
        {
            var b = new Bancada((c, t) => new ComRecursos(c, t, r => { r.VelocidadePan = 1; r.VelocidadeTilt = 1; }));
            b.Segurar(0.04, 0, 0, 4000);
            b.Soltar();
            int devagar = b.Camera.Giros(Eixo.Pan).Count(c => c.Valor == 1);
            Assert.InRange(devagar, 3, 12);
            Assert.All(b.Camera.Giros(Eixo.Pan), c => Assert.InRange(c.Valor, 0, 1));

            var direto = new Bancada((c, t) => new ComRecursos(c, t, r => { r.VelocidadePan = 1; r.VelocidadeTilt = 1; }));
            direto.Segurar(0.35, 0, 0, 4000);
            Assert.Single(direto.Camera.Giros(Eixo.Pan), c => c.Valor == 1);
        }

        [Fact]
        public void Camera_sem_velocidade_anda_por_posicao_e_respeita_o_limite()
        {
            var b = new Bancada((c, t) => new ComRecursos(c, t, r => { r.VelocidadePan = 0; r.VelocidadeTilt = 0; }));
            b.Segurar(1, 0, 0, 900);
            int[] passos = b.Camera.Destinos(Eixo.Pan).Select(c => c.Valor).ToArray();
            Assert.True(passos.Length >= 4);
            Assert.Equal(passos.OrderBy(v => v), passos);
            Assert.Empty(b.Camera.Giros(Eixo.Pan));

            b.Soltar();
            b.Camera.Comandos.Clear();
            b.Esperar(1000);
            Assert.Empty(b.Camera.Comandos);

            b.Segurar(1, 0, 0, 20000);
            Assert.Equal(170, b.Camera.Destinos(Eixo.Pan).Last().Valor);
        }

        [Fact]
        public void Zoom_segurado_cresce_em_proporcao_e_para_ao_soltar()
        {
            var b = new Bancada();
            b.Segurar(0, 0, 0.5, 1000);
            double z1 = b.Zoom;
            b.Segurar(0, 0, 0.5, 1000);
            double z2 = b.Zoom;
            b.Segurar(0, 0, 0.5, 1000);
            double z3 = b.Zoom;
            Assert.True(z1 > 110, $"zoom {z1}");
            Assert.InRange((z3 / z2) / (z2 / z1), 0.85, 1.15);

            b.Soltar();
            b.Esperar(500);
            int parado = b.Zoom;
            b.Esperar(1500);
            Assert.Equal(parado, b.Zoom);
        }

        [Theory]
        [InlineData(0.5, 0.25, 0)]
        [InlineData(0.5, 0.25, 300)]
        [InlineData(0.5, 0.25, 900)]
        [InlineData(1, 0.25, 0)]
        [InlineData(1, 0.25, 300)]
        [InlineData(1, 0.1, 300)]
        public void Soltar_o_zoom_nao_faz_a_lente_voltar(double forca, double porSegundo, int atraso)
        {
            foreach (int sentido in new[] { 1, -1 })
            {
                var b = new Bancada((c, t) => new LenteLenta(c, t, porSegundo, atraso));
                b.Segurar(0, 0, sentido * forca, 1200);
                long soltou = b.Agora;
                b.Soltar();
                b.Esperar(4000);
                double voltou = ((LenteLenta)b.Camera).Voltou(soltou, sentido);
                Assert.True(voltou < 0.005, $"sentido {sentido}: voltou {voltou:P1} do curso");
            }
        }

        [Theory]
        [InlineData(1, 0.1, 0)]
        [InlineData(1, 0.1, 300)]
        [InlineData(0.5, 0.1, 0)]
        [InlineData(1, 0.25, 0)]
        public void Lente_mais_lenta_que_o_pedido_para_logo_depois_de_soltar(double forca, double porSegundo, int atraso)
        {
            var b = new Bancada((c, t) => new LenteLenta(c, t, porSegundo, atraso));
            var lente = (LenteLenta)b.Camera;
            b.Segurar(0, 0, forca, 1800);
            double aoSoltar = lente.Em(b.Agora);
            b.Soltar();
            b.Esperar(4000);
            double segundos = (lente.Em(b.Agora) - aoSoltar) / (porSegundo * LenteLenta.Curso);
            Assert.InRange(segundos, -0.01, 0.6);
        }

        [Fact]
        public void Cliques_do_scroll_se_somam()
        {
            var b = new Bancada();
            b.Motor.PassoZoom(1, b.Agora);
            b.Motor.PassoZoom(1, b.Agora);
            b.Motor.PassoZoom(1, b.Agora);
            b.Esperar(1500);
            Assert.InRange(b.Zoom, 121, 124);
            b.Motor.PassoZoom(-10, b.Agora);
            b.Esperar(1500);
            Assert.Equal(100, b.Zoom);
        }

        [Fact]
        public void Ir_ao_preset_primeiro_para_o_movimento()
        {
            var b = new Bancada();
            b.Segurar(1, 0, 0, 500);
            b.Camera.Comandos.Clear();
            b.Motor.Ir(new Posicao { Pan = -40, Tilt = 10, Zoom = 300 }, b.Agora);
            b.Esperar(6000);
            Assert.Equal("girar", b.Camera.Comandos[0].Tipo);
            Assert.Equal(0, b.Camera.Comandos[0].Valor);
            Assert.Equal(new[] { -40, 10, 300 }, new[] { b.Pan, b.Tilt, b.Zoom });
        }

        [Fact]
        public void Preset_insiste_ate_chegar_quando_a_camera_esquece_um_eixo()
        {
            var b = new Bancada((c, t) => new EsqueceOOutroEixo(c, t));
            b.Motor.Ir(new Posicao { Pan = 60, Tilt = 25, Zoom = 100 }, b.Agora);
            b.Esperar(12000);
            Assert.Equal(new[] { 60, 25 }, new[] { b.Pan, b.Tilt });
        }

        [Fact]
        public void Mexer_na_camera_cancela_a_ida_ao_preset()
        {
            var b = new Bancada((c, t) => new EsqueceOOutroEixo(c, t));
            b.Motor.Ir(new Posicao { Pan = 120, Tilt = 25, Zoom = 100 }, b.Agora);
            b.Esperar(300);
            b.Segurar(-1, 0, 0, 500);
            b.Soltar();
            b.Camera.Comandos.Clear();
            b.Esperar(6000);
            Assert.Empty(b.Camera.Destinos(Eixo.Pan));
        }

        [Fact]
        public void Camera_que_nao_conta_onde_esta_passa_a_andar_por_posicao()
        {
            var b = new Bancada((c, t) => new NaoContaOndeEsta(c, t));
            for (int i = 0; i < 2; i++) { b.Segurar(0.35, 0, 0, 900); b.Soltar(); b.Esperar(800); }
            Assert.True(b.Motor.PorPosicao);

            b.Camera.Comandos.Clear();
            b.Segurar(0.35, 0, 0, 900);
            Assert.NotEmpty(b.Camera.Destinos(Eixo.Pan));
            Assert.Empty(b.Camera.Giros(Eixo.Pan));
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(0.35)]
        [InlineData(0.2)]  // velocidade normal com o zoom pela metade
        public void Camera_que_ignora_o_giro_anda_por_posicao_no_mesmo_toque(double x)
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
            b.Segurar(x, 0, 0, 2500);
            Assert.True(b.Motor.PorPosicao);
            Assert.True(b.Pan >= 5, $"pan {b.Pan}");
        }

        [Fact]
        public void Arrastar_o_circulo_tambem_descobre_a_camera_que_ignora_o_giro()
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
            for (int i = 0; i < 25; i++) b.Segurar(0.35, i % 2 == 0 ? 0.04 : -0.04, 0, 100); // a mão treme para cima e para baixo
            Assert.True(b.Pan >= 5, $"pan {b.Pan}");
        }

        [Fact]
        public void Toques_curtos_tambem_descobrem_a_camera_que_ignora_o_giro()
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
            for (int i = 0; i < 14; i++) { b.Segurar(0.35, 0, 0, 200); b.Soltar(); b.Esperar(200); }
            b.Esperar(1000);
            int antes = b.Pan;
            b.Segurar(0.35, 0, 0, 600);
            Assert.True(b.Pan >= antes + 4, $"de {antes} a {b.Pan}");
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(0.35)]
        [InlineData(0.04)] // ajuste fino, com Shift
        public void Camera_que_gira_de_verdade_nunca_e_interrompida(double x)
        {
            var b = new Bancada();
            for (int i = 0; i < 3; i++) { b.Segurar(i % 2 == 0 ? x : -x, 0, 0, 2000); b.Soltar(); b.Esperar(1500); }
            Assert.False(b.Motor.PorPosicao);
            Assert.Empty(b.Camera.Destinos(Eixo.Pan));
            Assert.Equal(6, b.Camera.Giros(Eixo.Pan).Count(c => c.Valor == 0)); // só as paradas de soltar: uma e a repetida, três vezes
        }

        [Fact]
        public void Camera_que_so_conta_a_posicao_depois_de_parar_continua_girando()
        {
            var b = new Bancada((c, t) => new ContaDepoisDeParar(c, t));
            b.Segurar(0.35, 0, 0, 2500);
            Assert.False(b.Motor.PorPosicao);
            b.Soltar();
            b.Esperar(1500);

            b.Camera.Comandos.Clear();
            b.Segurar(0.35, 0, 0, 2500);
            Assert.DoesNotContain(b.Camera.Giros(Eixo.Pan), c => c.Valor == 0); // já se sabe que ela gira: nada de parar no meio
            Assert.Empty(b.Camera.Destinos(Eixo.Pan));
        }

        [Fact]
        public void Camera_que_nao_obedece_de_jeito_nenhum_e_denunciada()
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t) { NemPorPosicao = true });
            Assert.False(b.Motor.Desobedeceu);
            b.Segurar(0.35, 0, 0, 4000);
            Assert.True(b.Motor.Desobedeceu);
            b.Soltar();
            b.Esperar(1000);
            Assert.Equal(0, b.Pan);
        }

        [Fact]
        public void Soltar_a_seta_para_mesmo_quando_a_camera_anda_atras_do_destino()
        {
            var b = new Bancada((c, t) => new ViajaDevagar(c, t));
            b.Segurar(1, 0, 0, 3500);
            int aoSoltar = b.Pan;
            Assert.True(aoSoltar >= 5, $"pan {aoSoltar}");
            b.Soltar();
            b.Esperar(3000);
            Assert.InRange(b.Pan, aoSoltar - 2, aoSoltar + 3);
        }

        [Fact]
        public void Quem_ja_sabe_que_a_camera_ignora_o_giro_anda_por_posicao_desde_o_primeiro_toque()
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
            b.Motor.Preferir(porPosicao: true);
            b.Segurar(0.35, 0, 0, 500);
            Assert.True(b.Pan >= 4, $"pan {b.Pan}");
            Assert.Empty(b.Camera.Giros(Eixo.Pan));
        }

        [Theory]
        [InlineData(0.35, 100)]
        [InlineData(0.35, 300)] // foi assim na igreja: para os lados ia bem, para cima quase nada
        [InlineData(1.0, 1000)]
        public void Por_posicao_a_camera_sobe_tao_depressa_quanto_vai_para_o_lado(double forca, int zoom)
        {
            int Andar(double x, double y)
            {
                var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
                b.Camera.Apontar(Eixo.Zoom, zoom);
                b.Motor.Preferir(porPosicao: true);
                b.Esperar(6000);
                b.Segurar(x, y, 0, 1000);
                b.Soltar();
                b.Esperar(2000);
                return Math.Abs(b.Pan) + Math.Abs(b.Tilt);
            }
            int lado = Andar(forca, 0);
            Assert.True(lado >= 5, $"lado {lado}");
            Assert.InRange(Andar(0, forca), lado * 0.8, lado * 1.2);
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(-1, 0)]
        [InlineData(0, 1)]
        [InlineData(0, -1)]
        public void Toque_curto_por_posicao_anda_um_passo_para_qualquer_lado(int x, int y)
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
            b.Camera.Apontar(Eixo.Zoom, 1000);
            b.Motor.Preferir(porPosicao: true);
            b.Esperar(6000);
            for (int toque = 1; toque <= 3; toque++)
            {
                b.Segurar(x * 0.08, y * 0.08, 0, 80); // a velocidade mais baixa
                b.Soltar();
                b.Esperar(600);
                Assert.Equal(new[] { x * toque, y * toque }, new[] { b.Pan, b.Tilt });
            }
        }

        [Fact]
        public void Mao_tremendo_no_circulo_nao_vira_toque_para_cima_e_para_baixo()
        {
            var b = new Bancada((c, t) => new IgnoraOGiro(c, t));
            b.Motor.Preferir(porPosicao: true);
            for (int i = 0; i < 20; i++) b.Segurar(0.35, new[] { 0, 0.01, 0, -0.01 }[i % 4], 0, 100);
            b.Soltar();
            Assert.Empty(b.Camera.Destinos(Eixo.Tilt));
        }

        [Fact]
        public void Quem_ja_andou_por_posicao_para_o_lado_nao_volta_a_girar_por_causa_da_altura()
        {
            var b = new Bancada((c, t) => new NaoContaAAltura(c, t));
            b.Segurar(0.35, 0, 0, 2500);
            b.Soltar();
            b.Esperar(1000);
            Assert.True(b.Motor.PorPosicao);

            b.Camera.Comandos.Clear();
            b.Segurar(0, 0.35, 0, 4000);
            Assert.True(b.Motor.PorPosicao);
            Assert.InRange(((NaoContaAAltura)b.Camera).AlturaDeVerdade, 38, 90); // sem ficar parando para conferir
            Assert.Empty(b.Camera.Giros(Eixo.Tilt));
        }

        [Fact]
        public void Camera_encostada_no_limite_nao_e_confundida_com_camera_que_nao_informa()
        {
            var b = new Bancada();
            b.Camera.Apontar(Eixo.Pan, 170);
            b.Esperar(5000);
            for (int i = 0; i < 4; i++) { b.Segurar(1, 0, 0, 900); b.Soltar(); b.Esperar(800); }
            Assert.False(b.Motor.PorPosicao);
        }
    }

    public class FaixaTestes
    {
        [Theory]
        [InlineData(0, 100, 1, 41.6, 42)]
        [InlineData(0, 100, 1, 500, 100)]
        [InlineData(0, 100, 1, -3, 0)]
        [InlineData(-10, 10, 4, 1, 2)]     // passos contados a partir do mínimo: -10, -6, -2, 2, 6, 10
        [InlineData(-10, 10, 4, 9, 10)]
        [InlineData(0, 10, 0, 3.2, 3)]     // passo zero quer dizer "não informado"
        public void Ajusta_para_um_valor_que_a_camera_aceita(int min, int max, int passo, double pedido, int esperado)
        {
            Assert.Equal(esperado, new Faixa(min, max, passo, min).Ajustar(pedido));
        }
    }
}
