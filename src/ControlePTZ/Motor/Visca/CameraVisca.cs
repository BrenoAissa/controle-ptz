using System;

namespace ControlePTZ.Motor.Visca
{
    /// <summary>
    /// Câmera controlada por VISCA, pela rede ou pelo cabo serial. Os bytes vêm dos manuais da Zowietek e da FoMaKo, câmeras parecidas:
    /// o manual da HCSTVCON não foi encontrado, então tudo aqui espera confirmação na câmera da igreja.
    /// </summary>
    public sealed class CameraVisca : ICamera
    {
        private const byte Liga = 0x02, Desliga = 0x03;
        private const byte RapidezDePan = 0x14, RapidezDeTilt = 0x10;

        private readonly LinhaVisca _linha;
        private int _pan, _tilt, _falhas;
        private int? _destinoPan, _destinoTilt;

        public CameraVisca(LinhaVisca linha)
        {
            _linha = linha;
            Recursos = new Recursos
            {
                VelocidadePan = 24, VelocidadeTilt = 20, VelocidadeZoom = 8, VelocidadeFoco = 1,
                Zoom = new Faixa(0, 0x4000, 1, 0),
                Brilho = new Faixa(0, 14, 1, 7),
                Contraste = new Faixa(0, 14, 1, 7),
                Saturacao = new Faixa(0, 14, 1, 4),
                Contraluz = new Faixa(0, 1, 1, 0),
                FocoAutomatico = true, PresetsNaCamera = true, Seguir = true, Menu = true, Dormir = true, Recalibrar = true
            };
            if (LerPanTilt(out int pan, out int tilt))
            {
                bool usual = Math.Abs(pan) <= 2448 && tilt >= -432 && tilt <= 1296;
                Recursos.Pan = usual ? new Faixa(-2448, 2448, 1, 0) : new Faixa(-0x7FFF, 0x7FFF, 1, 0);
                Recursos.Tilt = usual ? new Faixa(-432, 1296, 1, 0) : new Faixa(-0x7FFF, 0x7FFF, 1, 0);
            }
        }

        public string Nome => _linha.Descricao;
        public Recursos Recursos { get; }

        public void Girar(Eixo eixo, int velocidade)
        {
            if (eixo == Eixo.Zoom || eixo == Eixo.Foco)
            {
                byte comando = (byte)(eixo == Eixo.Zoom ? 0x07 : 0x08);
                byte valor = velocidade == 0 ? (byte)0 : (byte)((velocidade > 0 ? 0x20 : 0x30) | Math.Min(7, Math.Abs(velocidade) - 1));
                _linha.Mandar(0x81, 0x01, 0x04, comando, valor, 0xFF);
                return;
            }
            if (eixo == Eixo.Pan) _pan = velocidade; else _tilt = velocidade;
            _destinoPan = _destinoTilt = null;
            _linha.Mandar(0x81, 0x01, 0x06, 0x01,
                (byte)Math.Max(1, Math.Min(0x18, Math.Abs(_pan))), (byte)Math.Max(1, Math.Min(0x14, Math.Abs(_tilt))),
                (byte)(_pan == 0 ? 3 : _pan < 0 ? 1 : 2), (byte)(_tilt == 0 ? 3 : _tilt > 0 ? 1 : 2), 0xFF);
        }

        public void Apontar(Eixo eixo, int valor)
        {
            if (eixo == Eixo.Zoom || eixo == Eixo.Foco)
            {
                _linha.Mandar(0x81, 0x01, 0x04, (byte)(eixo == Eixo.Zoom ? 0x47 : 0x48), N(valor, 3), N(valor, 2), N(valor, 1), N(valor, 0), 0xFF);
                return;
            }
            // O comando leva os dois eixos: o que não foi pedido continua no destino anterior ou onde está.
            if (_destinoPan == null || _destinoTilt == null)
            {
                if (!LerPanTilt(out int pan, out int tilt)) throw new CameraException("A câmera não informou a posição.");
                _destinoPan = pan;
                _destinoTilt = tilt;
            }
            if (eixo == Eixo.Pan) _destinoPan = valor; else _destinoTilt = valor;
            int p = _destinoPan.Value, t = _destinoTilt.Value;
            _linha.Mandar(0x81, 0x01, 0x06, 0x02, RapidezDePan, RapidezDeTilt,
                N(p, 3), N(p, 2), N(p, 1), N(p, 0), N(t, 3), N(t, 2), N(t, 1), N(t, 0), 0xFF);
        }

        public int? Ler(Eixo eixo)
        {
            if (eixo == Eixo.Pan || eixo == Eixo.Tilt)
                return LerPanTilt(out int pan, out int tilt) ? eixo == Eixo.Pan ? pan : tilt : (int?)null;
            byte[] r = _linha.Perguntar(0x81, 0x09, 0x04, (byte)(eixo == Eixo.Zoom ? 0x47 : 0x48), 0xFF);
            return r == null || r.Length < 4 ? (int?)null : Juntar(r, 0);
        }

        public void FocoAutomatico(bool ligado) => _linha.Mandar(0x81, 0x01, 0x04, 0x38, ligado ? Liga : Desliga, 0xFF);

        public bool? LerFocoAutomatico()
        {
            byte[] r = _linha.Perguntar(0x81, 0x09, 0x04, 0x38, 0xFF);
            return r == null ? (bool?)null : r[0] == Liga;
        }

        public bool OutroZoom() => false;
        public string GiroDoZoom { get => ""; set { } }
        public void Ajustar(Ajuste ajuste, int valor)
        {
            switch (ajuste)
            {
                case Ajuste.Contraluz: _linha.Mandar(0x81, 0x01, 0x04, 0x33, valor > 0 ? Liga : Desliga, 0xFF); break;
                case Ajuste.Brilho: _linha.Mandar(0x81, 0x01, 0x04, 0xA1, 0, 0, N(valor, 1), N(valor, 0), 0xFF); break;
                case Ajuste.Contraste: _linha.Mandar(0x81, 0x01, 0x04, 0xA2, 0, 0, N(valor, 1), N(valor, 0), 0xFF); break;
                default: _linha.Mandar(0x81, 0x01, 0x04, 0x49, 0, 0, 0, N(valor, 0), 0xFF); break;
            }
        }

        public int? LerAjuste(Ajuste ajuste)
        {
            byte comando = (byte)(ajuste == Ajuste.Contraluz ? 0x33 : ajuste == Ajuste.Brilho ? 0xA1 : ajuste == Ajuste.Contraste ? 0xA2 : 0x49);
            byte[] r = _linha.Perguntar(0x81, 0x09, 0x04, comando, 0xFF);
            if (r == null || r.Length == 0) return null;
            if (ajuste == Ajuste.Contraluz) return r[0] == Liga ? 1 : 0;
            return r.Length < 4 ? (int?)null : r[2] << 4 | r[3];
        }

        public void Funcao(Funcao funcao, bool ligar)
        {
            switch (funcao)
            {
                case Motor.Funcao.Recalibrar: _linha.Mandar(0x81, 0x01, 0x06, 0x05, 0xFF); break;
                case Motor.Funcao.Dormir: _linha.Mandar(0x81, 0x01, 0x04, 0x00, ligar ? Desliga : Liga, 0xFF); break;
                case Motor.Funcao.Seguir:
                    // "02 00" desliga em uma marca e liga em outra; por isso só entra se "03 00" for recusado.
                    if (ligar) Tentar(new byte[] { 0x81, 0x0A, 0x01, 0x32, 0, 0, 0x02, 0x01, 0xFF });
                    else Tentar(new byte[] { 0x81, 0x0A, 0x01, 0x32, 0, 0, 0x03, 0x00, 0xFF }, new byte[] { 0x81, 0x0A, 0x01, 0x32, 0, 0, 0x02, 0x00, 0xFF });
                    break;
                default:
                    byte estado = ligar ? Liga : Desliga;
                    Tentar(new byte[] { 0x81, 0x01, 0x04, 0x06, 0x06, estado, 0xFF }, new byte[] { 0x81, 0x01, 0x06, 0x06, estado, 0xFF });
                    break;
            }
        }

        public void Memoria(bool gravar, int numero)
        {
            _destinoPan = _destinoTilt = null;
            _linha.Mandar(0x81, 0x01, 0x04, 0x3F, (byte)(gravar ? 1 : 2), (byte)numero, 0xFF);
        }

        public void Centro()
        {
            _destinoPan = _destinoTilt = null;
            _linha.Mandar(0x81, 0x01, 0x06, 0x04, 0xFF);
        }

        public bool OutroGiro() => false;
        public string Giro { get => ""; set { } }

        public void PararLente() => Girar(Eixo.Zoom, 0);
        public void InsistirParada()
        {
            _pan = _tilt = 0;
            Girar(Eixo.Pan, 0);
        }

        public bool Viva()
        {
            try
            {
                bool respondeu = Ler(Eixo.Zoom) != null || _linha.Perguntar(0x81, 0x09, 0x04, 0x00, 0xFF) != null;
                _falhas = respondeu ? 0 : _falhas + 1;
                return _falhas < 3;
            }
            catch (CameraException) { return false; } // a conexão caiu e só volta abrindo outra
        }

        public string Detalhes()
        {
            byte[] versao = _linha.Perguntar(0x81, 0x09, 0x00, 0x02, 0xFF);
            return $"{_linha.Descricao}, {_linha.Forma}\nVersão: {(versao == null ? "sem resposta" : BitConverter.ToString(versao))}\n"
                + $"Pan: {Ler(Eixo.Pan)} Tilt: {Ler(Eixo.Tilt)} Zoom: {Ler(Eixo.Zoom)} Foco: {Ler(Eixo.Foco)}\n";
        }

        public void Dispose() => _linha.Dispose();

        private void Tentar(params byte[][] formas)
        {
            foreach (byte[] forma in formas)
                if (_linha.MandarEConfirmar(forma) != LinhaVisca.Resposta.Recusado) return;
            throw new CameraException("Esta câmera não aceitou o comando.");
        }

        private bool LerPanTilt(out int pan, out int tilt)
        {
            pan = tilt = 0;
            byte[] r = _linha.Perguntar(0x81, 0x09, 0x06, 0x12, 0xFF);
            if (r == null || r.Length < 8) return false;
            pan = (short)Juntar(r, 0);
            tilt = (short)Juntar(r, 4);
            return true;
        }

        private static int Juntar(byte[] r, int i) => r[i] << 12 | r[i + 1] << 8 | r[i + 2] << 4 | r[i + 3];
        private static byte N(int valor, int casa) => (byte)(valor >> (4 * casa) & 0x0F);
    }
}
