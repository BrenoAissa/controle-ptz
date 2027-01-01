using System;
using System.Collections.Generic;
using System.Linq;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>
    /// A HCSTVCON da igreja, como o vídeo de 31/12/2026 mostrou: cada posição pedida vira um movimento completo, com arranque e freada, e a
    /// seguinte só vale quando ele acaba. Um toque de 3 graus leva 0,2 s, e com a seta segurada ela fazia lances de 6 graus em 0,28 s.
    /// A ordem de girar é aceita e ignorada, a não ser que um dos outros comandos funcione.
    /// </summary>
    internal sealed class CameraDaIgreja : Gravadora
    {
        private const double GrausPorSegundoAoQuadrado = 306, MaisRapida = 100;

        private sealed class Motor
        {
            public double De, Para, Velocidade, Dura;
            public long Inicio;
            public int? Depois;
            public int Parada;
        }

        private readonly Dictionary<Eixo, Motor> _motores = new Dictionary<Eixo, Motor> { [Eixo.Pan] = new Motor(), [Eixo.Tilt] = new Motor() };
        private int _comando = -1, _lente = -1;

        /// <summary>Qual dos outros comandos gira (ou move a lente) sem parar, contando de 0. Nulo: nenhum.</summary>
        public int? GiraCom, LenteCom;
        /// <summary>O comando que gira ignora a parada.</summary>
        public bool NaoPara;
        /// <summary>A posição informada só muda depois que ela para.</summary>
        public bool ContaSoParada;

        public CameraDaIgreja(ICamera dentro, Func<long> agora) : base(dentro, agora) { }

        public double Exato(Eixo eixo) { Motor m = _motores[eixo]; return Onde(m, eixo); }

        public override void Apontar(Eixo eixo, int valor)
        {
            if (!_motores.TryGetValue(eixo, out Motor m)) { base.Apontar(eixo, valor); return; }
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "apontar", Eixo = eixo, Valor = valor });
            double onde = Onde(m, eixo);
            if (m.Dura > 0) { m.Depois = valor; return; }
            m.De = onde;
            m.Velocidade = 0;
            Partir(m, valor, Agora());
        }

        public override void Girar(Eixo eixo, int velocidade)
        {
            Comandos.Add(new Comando { Hora = Agora(), Tipo = "girar", Eixo = eixo, Valor = velocidade });
            if (eixo == Eixo.Zoom) { if (_lente == LenteCom && LenteCom != null && !(NaoPara && velocidade == 0)) Dentro.Girar(eixo, velocidade); return; }
            if (GiraCom == null || _comando != GiraCom || (NaoPara && velocidade == 0)) return;
            Motor m = _motores[eixo];
            m.De = Onde(m, eixo);
            m.Dura = 0;
            m.Depois = null;
            m.Inicio = Agora();
            m.Velocidade = velocidade / 24.0 * MaisRapida;
        }

        public override int? Ler(Eixo eixo)
        {
            if (!_motores.TryGetValue(eixo, out Motor m)) return base.Ler(eixo);
            int onde = (int)Math.Round(Onde(m, eixo));
            if (m.Dura == 0 && m.Velocidade == 0) m.Parada = onde;
            return ContaSoParada ? m.Parada : onde;
        }

        public override bool OutroGiro() { if (++_comando < 5) return true; _comando = -1; return false; }
        public override string Giro { get => Nome(_comando); set => _comando = Numero(value); }
        public override bool OutroZoom() { if (++_lente < 4) return true; _lente = -1; return false; }
        public override string GiroDoZoom { get => Nome(_lente); set => _lente = Numero(value); }

        private static new string Nome(int comando) => comando < 0 ? "" : "comando " + comando;
        private static int Numero(string nome) => nome.StartsWith("comando ") ? int.Parse(nome.Substring(8)) : -1;

        private static void Partir(Motor m, int para, long quando)
        {
            m.Para = para;
            m.Inicio = quando;
            m.Depois = null;
            m.Dura = 2000 * Math.Sqrt(Math.Abs(m.Para - m.De) / GrausPorSegundoAoQuadrado);
        }

        private double Onde(Motor m, Eixo eixo)
        {
            long agora = Agora();
            Faixa faixa = Recursos.FaixaDe(eixo);
            if (m.Velocidade != 0) return Math.Max(faixa.Min, Math.Min(faixa.Max, m.De + m.Velocidade * (agora - m.Inicio) / 1000));
            while (m.Dura > 0 && agora >= m.Inicio + m.Dura)
            {
                long fim = (long)Math.Ceiling(m.Inicio + m.Dura);
                m.De = m.Para;
                m.Dura = 0;
                if (m.Depois != null) Partir(m, m.Depois.Value, fim);
            }
            if (m.Dura == 0) return m.De;
            double parte = (agora - m.Inicio) / m.Dura;
            return m.De + (m.Para - m.De) * (parte < 0.5 ? 2 * parte * parte : 1 - 2 * (1 - parte) * (1 - parte));
        }
    }

    public class ContinuoTestes
    {
        private static Bancada Igreja(out CameraDaIgreja camera, Action<CameraDaIgreja> muda = null)
        {
            CameraDaIgreja c = null;
            var b = new Bancada((dentro, agora) => c = new CameraDaIgreja(dentro, agora));
            muda?.Invoke(c);
            camera = c;
            b.Motor.Preferir(porPosicao: true); // já se sabe que ela ignora o comando comum
            return b;
        }

        /// <summary>Segura a seta e mede a velocidade e o quanto a imagem balança em volta de um giro uniforme, em graus.</summary>
        private static double Balanco(Bancada b, CameraDaIgreja c, double x, double y, long ms, out double velocidade)
        {
            Eixo eixo = x != 0 ? Eixo.Pan : Eixo.Tilt;
            long inicio = b.Agora;
            var t = new List<double>();
            var onde = new List<double>();
            for (long fim = b.Agora + ms; b.Agora < fim;)
            {
                if (b.Agora % 100 == 0) b.Motor.Mover(x, y, 0, b.Agora);
                b.Agora += 10;
                b.Motor.Tick(b.Agora);
                if (b.Agora - inicio < 800) continue;
                t.Add((b.Agora - inicio) / 1000.0);
                onde.Add(c.Exato(eixo));
            }
            double mt = t.Average(), mo = onde.Average();
            double v = t.Zip(onde, (a, o) => (a - mt) * (o - mo)).Sum() / t.Sum(a => (a - mt) * (a - mt));
            velocidade = Math.Abs(v);
            return t.Zip(onde, (a, o) => Math.Abs(o - mo - v * (a - mt))).Max();
        }

        [Theory]
        [InlineData(0.35, 0.35, 10, 16)] // no vídeo, com a velocidade normal, o balanço passava de 0,7 grau
        [InlineData(1.0, 1.2, 20, 30)]
        [InlineData(0.08, 0.6, 3, 7)]
        public void Sem_comando_de_girar_a_seta_anda_em_passos_curtos_e_iguais(double forca, double balanco, double devagar, double depressa)
        {
            foreach (bool lado in new[] { true, false })
            {
                Bancada b = Igreja(out CameraDaIgreja c);
                b.Motor.Lembrar(Movimentador.Nenhum, Movimentador.Nenhum);
                double mediu = Balanco(b, c, lado ? forca : 0, lado ? 0 : forca, 2800, out double velocidade);
                Assert.True(mediu <= balanco, $"balançou {mediu:0.00} graus a {velocidade:0.0} graus por segundo");
                Assert.InRange(velocidade, devagar, depressa);
                Assert.Empty(c.Giros(Eixo.Pan));
            }
        }

        [Fact]
        public void Por_passos_a_camera_para_logo_que_a_seta_e_solta()
        {
            Bancada b = Igreja(out CameraDaIgreja c);
            b.Motor.Lembrar(Movimentador.Nenhum, null);
            b.Segurar(0.35, 0, 0, 2000);
            double aoSoltar = c.Exato(Eixo.Pan);
            b.Soltar(); b.Esperar(2000);
            Assert.InRange(c.Exato(Eixo.Pan), aoSoltar, aoSoltar + 3);
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(2, false)]
        [InlineData(4, false)]
        [InlineData(1, true)]
        public void Com_a_seta_segurada_acha_sozinho_o_comando_que_gira_sem_parar(int qual, bool contaSoParada)
        {
            Bancada b = Igreja(out CameraDaIgreja c, x => { x.GiraCom = qual; x.ContaSoParada = contaSoParada; });
            Assert.Null(b.Motor.GiroQueAnda);
            for (int i = 0; i < 8 && b.Motor.GiroQueAnda == null; i++) { b.Segurar(i % 2 == 0 ? 0.35 : -0.35, 0, 0, 3000); b.Soltar(); b.Esperar(700); }
            Assert.Equal("comando " + qual, b.Motor.GiroQueAnda);
            Assert.False(b.Motor.PorPosicao);

            c.Comandos.Clear();
            double balanco = Balanco(b, c, c.Exato(Eixo.Pan) > 0 ? -0.35 : 0.35, 0, 2500, out double velocidade);
            Assert.True(balanco < 0.15, $"balançou {balanco:0.00}");
            Assert.InRange(velocidade, 20, 50);
            Assert.Empty(c.Destinos(Eixo.Pan));
            double aoSoltar = c.Exato(Eixo.Pan);
            b.Soltar(); b.Esperar(2500);
            Assert.InRange(Math.Abs(c.Exato(Eixo.Pan) - aoSoltar), 0, 2.5);
        }

        [Fact]
        public void Se_nenhum_comando_gira_ela_tenta_cada_um_uma_vez_e_segue_por_passos()
        {
            Bancada b = Igreja(out CameraDaIgreja c);
            for (int i = 0; i < 8; i++) { b.Segurar(i % 2 == 0 ? 0.35 : -0.35, 0, 0, 3000); b.Soltar(); b.Esperar(700); }
            Assert.Equal(Movimentador.Nenhum, b.Motor.GiroQueAnda);
            Assert.True(b.Motor.PorPosicao);
            Assert.Equal(5, c.Giros(Eixo.Pan).Count(g => g.Valor != 0));

            c.Comandos.Clear();
            double antes = c.Exato(Eixo.Pan);
            b.Segurar(0.35, 0, 0, 3000); b.Soltar(); b.Esperar(700);
            Assert.Empty(c.Giros(Eixo.Pan));
            Assert.InRange(c.Exato(Eixo.Pan) - antes, 25, 50);
        }

        [Fact]
        public void Enquanto_experimenta_a_camera_nunca_volta_para_tras()
        {
            Bancada b = Igreja(out CameraDaIgreja c);
            double maior = 0, recuo = 0;
            for (int i = 0; i < 1200; i++)
            {
                if (b.Agora % 100 == 0) b.Motor.Mover(0.35, 0, 0, b.Agora);
                b.Agora += 10; b.Motor.Tick(b.Agora);
                double onde = c.Exato(Eixo.Pan);
                maior = Math.Max(maior, onde);
                recuo = Math.Max(recuo, maior - onde);
            }
            Assert.True(maior > 60, $"andou {maior:0}");
            Assert.InRange(recuo, 0, 0.01);
        }

        [Theory]
        [InlineData(0.35, 300)]
        [InlineData(0.08, 3000)] // devagar demais para a prova valer
        public void Toque_curto_ou_ajuste_fino_nunca_vira_experiencia(double forca, long ms)
        {
            Bancada b = Igreja(out CameraDaIgreja c);
            for (int i = 0; i < 10; i++) { b.Segurar(i % 2 == 0 ? forca : -forca, 0, 0, ms); b.Soltar(); b.Esperar(900); }
            Assert.Empty(c.Giros(Eixo.Pan));
            Assert.Null(b.Motor.GiroQueAnda);
        }

        [Fact]
        public void Comando_que_gira_e_nao_para_e_abandonado()
        {
            Bancada b = Igreja(out CameraDaIgreja c, x => { x.GiraCom = 1; x.NaoPara = true; });
            for (int i = 0; i < 10; i++)
            {
                b.Segurar(i % 2 == 0 ? 0.35 : -0.35, 0, 0, 3000); b.Soltar(); b.Esperar(3000);
                double parada = c.Exato(Eixo.Pan);
                b.Esperar(1000);
                Assert.InRange(Math.Abs(c.Exato(Eixo.Pan) - parada), 0, 0.5); // nunca fica girando sozinha
            }
            Assert.NotEqual("comando 1", b.Motor.GiroQueAnda);
            Assert.True(b.Motor.PorPosicao);
        }

        /// <summary>
        /// Um dos outros comandos a faz girar, e a parada dele é ignorada. Girando, ela também não olha ordem de posição: só sossega com a
        /// parada de todos os jeitos. Uma Logitech PTZ Pro 2 ignora assim a parada de um dos comandos.
        /// </summary>
        private sealed class Desgovernada : Gravadora
        {
            private int _comando = -1, _lente = -1, _velocidade;
            private Eixo _eixo;
            private long _comecaEm;
            private bool _solta, _lenteSolta;
            public int Ruim = -2, LenteRuim = -2;
            /// <summary>Quanto ela demora para começar a girar, em milésimos.</summary>
            public int Demora;

            public Desgovernada(ICamera dentro, Func<long> agora) : base(dentro, agora) { }

            private void Passo()
            {
                if (_velocidade == 0 || Agora() < _comecaEm) return;
                Dentro.Girar(_eixo, _velocidade);
                _velocidade = 0;
                _solta = true;
            }

            public override void Girar(Eixo eixo, int velocidade)
            {
                Passo();
                Comandos.Add(new Comando { Hora = Agora(), Tipo = "girar", Eixo = eixo, Valor = velocidade });
                if (velocidade == 0) return;
                if (eixo == Eixo.Zoom)
                {
                    if (_lente != LenteRuim) return;
                    _lenteSolta = true;
                    Dentro.Girar(eixo, velocidade);
                    return;
                }
                if (_comando != Ruim) return;
                _eixo = eixo;
                _velocidade = velocidade;
                _comecaEm = Agora() + Demora;
                Passo();
            }

            public override void Apontar(Eixo eixo, int valor)
            {
                Passo();
                if (!(eixo == Eixo.Zoom ? _lenteSolta : _solta)) { base.Apontar(eixo, valor); return; }
                Comandos.Add(new Comando { Hora = Agora(), Tipo = "apontar", Eixo = eixo, Valor = valor });
            }

            public override int? Ler(Eixo eixo) { Passo(); return base.Ler(eixo); }
            public override void InsistirParada() { _velocidade = 0; _solta = false; Dentro.Girar(Eixo.Pan, 0); Dentro.Girar(Eixo.Tilt, 0); }
            public override void PararLente() { _lenteSolta = false; Dentro.Girar(Eixo.Zoom, 0); }
            public override bool OutroGiro() { if (++_comando < 5) return true; _comando = -1; return false; }
            public override string Giro { get => _comando < 0 ? "" : "comando " + _comando; set => _comando = -1; }
            public override bool OutroZoom() { if (++_lente < 4) return true; _lente = -1; return false; }
            public override string GiroDoZoom { get => _lente < 0 ? "" : "comando " + _lente; set => _lente = -1; }
        }

        private static Bancada Solta(Action<Desgovernada> muda)
        {
            var b = new Bancada((dentro, agora) => { var c = new Desgovernada(dentro, agora); muda(c); return c; });
            b.Motor.Preferir(porPosicao: true);
            return b;
        }

        private static void Correr(Bancada b, double x, double zoom, long ms)
        {
            for (long fim = b.Agora + ms; b.Agora < fim;)
            {
                if ((x != 0 || zoom != 0) && b.Agora % 100 == 0) b.Motor.Mover(x, 0, zoom, b.Agora);
                b.Agora += 10;
                b.Motor.Tick(b.Agora);
                Assert.InRange(b.Pan, -169, 169); // nunca vai parar no fim do curso
            }
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(2, 300)]
        [InlineData(4, 0)]
        [InlineData(4, 600)]
        [InlineData(3, 900)]
        public void Camera_que_gira_e_nao_obedece_a_nada_e_segurada_com_a_parada_de_todos_os_jeitos(int ruim, int demora)
        {
            Bancada b = Solta(c => { c.Ruim = ruim; c.Demora = demora; });
            for (int i = 0; i < 10; i++)
            {
                Correr(b, i % 2 == 0 ? 0.35 : -0.35, 0, 2500);
                b.Soltar(); Correr(b, 0, 0, 1300);
                int parada = b.Pan;
                Correr(b, 0, 0, 1500);
                Assert.Equal(parada, b.Pan);
            }
            Assert.Equal(Movimentador.Nenhum, b.Motor.GiroQueAnda);
            Assert.True(b.Motor.PorPosicao);

            b.Motor.Ir(new Posicao { Pan = 0, Tilt = 0 }, b.Agora); Correr(b, 0, 0, 5000);
            Assert.True(b.Motor.ChegouCerto);
            Assert.Equal(0, b.Pan);
        }

        [Theory]
        [InlineData(50)]
        [InlineData(250)]
        [InlineData(450)]
        public void Soltar_no_meio_da_experiencia_tambem_segura_a_camera_que_demora_a_girar(int demora)
        {
            for (int solta = 750; solta <= 1350; solta += 150)
            {
                Bancada b = Solta(c => { c.Ruim = 0; c.Demora = demora; });
                Correr(b, 0.35, 0, solta);
                b.Soltar(); Correr(b, 0, 0, 2500);
                int parada = b.Pan;
                Correr(b, 0, 0, 1500);
                Assert.Equal(parada, b.Pan);
            }
        }

        [Fact]
        public void Apertar_uma_cena_no_meio_da_experiencia_segura_a_camera_e_leva_ate_ela()
        {
            Bancada b = Solta(c => c.Ruim = 0);
            Correr(b, 0.35, 0, 850);
            Assert.NotEmpty(b.Camera.Giros(Eixo.Pan)); // já está experimentando
            b.Motor.Ir(new Posicao { Pan = -20, Tilt = 10 }, b.Agora); Correr(b, 0, 0, 5000);
            Assert.False(b.Motor.Viajando);
            Assert.True(b.Motor.ChegouCerto);
            Assert.Equal(new[] { -20, 10 }, new[] { b.Pan, b.Tilt });
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public void Lente_que_nao_obedece_a_nada_e_segurada_com_a_parada_de_todos_os_jeitos(int qual)
        {
            Bancada b = Solta(c => c.LenteRuim = qual);
            for (int i = 0; i < 14; i++)
            {
                Correr(b, 0, i % 2 == 0 ? 0.5 : -0.5, 2200);
                b.Soltar(); Correr(b, 0, 0, 1300);
                int parada = b.Zoom;
                Correr(b, 0, 0, 1000);
                Assert.InRange(b.Zoom, parada * 0.99, parada * 1.01);
                Assert.InRange(b.Zoom, 100, 1500);
            }
            Assert.Equal(Movimentador.Nenhum, b.Motor.ZoomQueAnda);
        }

        [Fact]
        public void O_que_foi_descoberto_vale_desde_o_primeiro_toque_de_outro_dia()
        {
            Bancada b = Igreja(out CameraDaIgreja c, x => x.GiraCom = 3);
            b.Motor.Lembrar("comando 3", null);
            b.Segurar(0.35, 0, 0, 400);
            Assert.NotEmpty(c.Giros(Eixo.Pan));
            Assert.Empty(c.Destinos(Eixo.Pan));
            Assert.Equal("comando 3", b.Motor.GiroQueAnda);
        }

        // ---------- lente ----------

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public void Com_a_tecla_de_zoom_segurada_acha_o_comando_que_move_a_lente_sem_parar(int qual)
        {
            Bancada b = Igreja(out CameraDaIgreja c, x => x.LenteCom = qual);
            Assert.Null(b.Motor.ZoomQueAnda);
            for (int i = 0; i < 6 && b.Motor.ZoomQueAnda == null; i++) { b.Segurar(0, 0, i % 2 == 0 ? 0.5 : -0.5, 3000); b.Soltar(); b.Esperar(700); }
            Assert.Equal("comando " + qual, b.Motor.ZoomQueAnda);

            b.Motor.ZoomPara(0.3, b.Agora); b.Esperar(4000);
            c.Comandos.Clear();
            b.Segurar(0, 0, 0.5, 1000);
            int aoSoltar = b.Zoom;
            b.Soltar(); b.Esperar(2000);
            Assert.Empty(c.Destinos(Eixo.Zoom));
            Assert.InRange(b.Zoom, aoSoltar, aoSoltar * 1.05);

            b.Motor.PassoZoom(3, b.Agora); b.Esperar(1500); // a roda do mouse continua indo ao valor certo
            Assert.InRange(b.Zoom, aoSoltar * 1.15, aoSoltar * 1.35);
        }

        [Fact]
        public void Se_nenhum_comando_move_a_lente_o_zoom_segue_por_posicao()
        {
            Bancada b = Igreja(out CameraDaIgreja c);
            for (int i = 0; i < 6; i++) { b.Segurar(0, 0, i % 2 == 0 ? 0.5 : -0.5, 3000); b.Soltar(); b.Esperar(700); }
            Assert.Equal(Movimentador.Nenhum, b.Motor.ZoomQueAnda);
            c.Comandos.Clear();
            int antes = b.Zoom;
            b.Segurar(0, 0, 0.5, 1500); b.Soltar(); b.Esperar(700);
            Assert.Empty(c.Giros(Eixo.Zoom));
            Assert.True(b.Zoom > antes * 1.5, $"de {antes} a {b.Zoom}");
        }

        [Fact]
        public void Lente_que_nao_para_e_segurada_por_posicao()
        {
            Bancada b = Igreja(out CameraDaIgreja c, x => { x.LenteCom = 0; x.NaoPara = true; });
            for (int i = 0; i < 6; i++)
            {
                b.Segurar(0, 0, i % 2 == 0 ? 0.3 : -0.3, 2000); b.Soltar(); b.Esperar(2500);
                int parada = b.Zoom;
                b.Esperar(1000);
                Assert.InRange(b.Zoom, parada * 0.99, parada * 1.01);
            }
            Assert.NotEqual("comando 0", b.Motor.ZoomQueAnda);
        }

        // ---------- o aplicativo inteiro ----------

        [Fact]
        public void O_comando_que_funciona_fica_guardado_de_um_dia_para_o_outro()
        {
            ICamera Monta(ICamera dentro, Func<long> agora) => new CameraDaIgreja(dentro, agora) { GiraCom = 1, LenteCom = 2 };
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta, monta: Monta))
                {
                    var visor = new HashSet<string>();
                    a.CadaPasso = () => visor.Add(a.Mensagem);
                    for (int i = 0; i < 5; i++) { a.Toque(i % 2 == 0 ? Tecla.Direita : Tecla.Esquerda, 4000); a.Esperar(1000); }
                    for (int i = 0; i < 4; i++) { a.Toque(i % 2 == 0 ? Tecla.Mais : Tecla.Menos, 3000); a.Esperar(1000); }
                    Assert.Contains("Achei o comando: agora ela gira sem parar", visor);
                    Assert.Contains("Achei o comando: agora dá zoom sem parar", visor);
                    a.Central.Encerrar();
                }
                using (var a = new Aplicativo(pasta, monta: Monta))
                {
                    a.Camera.Comandos.Clear();
                    a.Toque(Tecla.Direita, 400); a.Toque(Tecla.Mais, 400); a.Esperar(500);
                    Assert.DoesNotContain(a.Camera.Comandos, c => c.Tipo == "apontar");
                    Assert.True(a.Pan > 3, $"pan {a.Pan}");
                    a.Tela("camera", x => x.V = "usb:usb-1111-2222"); // escolher de novo na lista faz descobrir outra vez
                    Assert.Empty(a.Pedidos.Last(p => p.Tipo == "abrir").Jeitos);
                }
            }
        }

        [Fact]
        public void Quando_nenhum_comando_funciona_a_proxima_abertura_nao_experimenta_de_novo()
        {
            ICamera Monta(ICamera dentro, Func<long> agora) => new CameraDaIgreja(dentro, agora);
            using (var pasta = new PastaTemporaria())
            {
                using (var a = new Aplicativo(pasta, monta: Monta))
                {
                    for (int i = 0; i < 8; i++) { a.Toque(i % 2 == 0 ? Tecla.Direita : Tecla.Esquerda, 4000); a.Esperar(1000); }
                    a.Central.Encerrar();
                }
                using (var a = new Aplicativo(pasta, monta: Monta))
                {
                    a.Camera.Comandos.Clear();
                    for (int i = 0; i < 2; i++) { a.Toque(i % 2 == 0 ? Tecla.Direita : Tecla.Esquerda, 4000); a.Esperar(1000); }
                    Assert.Empty(a.Camera.Giros(Eixo.Pan));
                }
            }
        }

        [Theory]
        [InlineData(1, 0, "[OK] Giro sem parar: funciona", "[OK] Zoom sem parar: funciona")]
        [InlineData(null, null, "[ATENÇÃO] Giro sem parar: a câmera não obedeceu a nenhum", "[ATENÇÃO] Zoom sem parar: a câmera não obedeceu a nenhum")]
        public void O_teste_da_camera_experimenta_tudo_e_conta_o_que_funcionou(int? gira, int? lente, string linhaDoGiro, string linhaDoZoom)
        {
            using (var a = new Aplicativo(monta: (dentro, agora) => new CameraDaIgreja(dentro, agora) { GiraCom = gira, LenteCom = lente }))
            {
                a.Tela("testar");
                for (int i = 0; i < 120 && a.Tela().Teste?.Rodando != false; i++) a.Esperar(1000);
                string relatorio = a.Tela().Teste.Relatorio;
                Assert.Contains(linhaDoGiro, relatorio);
                Assert.Contains(linhaDoZoom, relatorio);
                Assert.Contains("[OK] Lados", relatorio);
                Assert.Contains("[OK] Zoom:", relatorio);
                Assert.InRange(a.Pan, -2, 2); // voltou para onde estava
            }
        }
    }
}
