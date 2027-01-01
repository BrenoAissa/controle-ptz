using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace ControlePTZ.Motor
{
    /// <summary>O que o painel pede ao motor. Uma linha de JSON por pedido.</summary>
    public sealed class Pedido
    {
        public string Tipo { get; set; }
        public string Id { get; set; }
        public string Nome { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public int N { get; set; }
        /// <summary>Em "abrir", quer dizer que a câmera pode ter ficado andando.</summary>
        public bool Liga { get; set; }
        /// <summary>Em "abrir", as câmeras que o painel já sabe que só andam por posição.</summary>
        public string[] PorPosicao { get; set; }
        /// <summary>Em "abrir", o que já se descobriu de cada câmera.</summary>
        public Dictionary<string, JeitoDaCamera> Jeitos { get; set; }
        public Posicao Posicao { get; set; }
    }

    /// <summary>O comando que faz esta câmera girar, e a lente andar, sem parar a cada passo. "nenhum": já se tentou tudo. Nulo: ainda não se sabe.</summary>
    public sealed class JeitoDaCamera
    {
        public string Giro { get; set; }
        public string Zoom { get; set; }
    }

    /// <summary>O que o motor conta ao painel.</summary>
    public sealed class Evento
    {
        public string Tipo { get; set; }
        public string Id { get; set; }
        public string Texto { get; set; }
        public int N { get; set; }
        public bool Certo { get; set; }
        public double Progresso { get; set; }
        public Posicao Posicao { get; set; }
        public EstadoCamera Estado { get; set; }
        public CameraDisponivel[] Cameras { get; set; }
    }

    public sealed class CameraDisponivel
    {
        public string Id { get; set; }
        public string Nome { get; set; }
        /// <summary>Modelo da câmera: os presets gravados valem para esta chave.</summary>
        public string Chave { get; set; }
    }

    public sealed class EstadoCamera
    {
        public bool Conectada { get; set; }
        /// <summary>O endereço da câmera aberta, como está na lista.</summary>
        public string Id { get; set; }
        public string Nome { get; set; }
        public string Chave { get; set; }
        public string Problema { get; set; }
        /// <summary>O que esta câmera faz por esta conexão: mover, zoom, presets, seguir...</summary>
        public string[] Tem { get; set; } = new string[0];
        public double Zoom { get; set; }
        public double Vezes { get; set; }
        public bool Movendo { get; set; }
        public bool Viajando { get; set; }
        public bool Testando { get; set; }
        public bool? FocoAuto { get; set; }
        public bool Contraluz { get; set; }
        public string Imagem { get; set; }
        public bool Seguindo { get; set; }
        public bool MenuAberto { get; set; }
        public bool Dormindo { get; set; }
        /// <summary>Como ela mostrou que anda: por posição ou com o comando de girar. Nulo enquanto não andou.</summary>
        public bool? PorPosicao { get; set; }
        public JeitoDaCamera Jeito { get; set; }
        /// <summary>Passos acima ou abaixo do normal. Nulo: esta câmera não tem brilho.</summary>
        public int? Brilho { get; set; }
    }

    public static class Json
    {
        public static string Escrever(object objeto) => Serializador().Serialize(objeto);
        public static T Ler<T>(string texto) => Serializador().Deserialize<T>(texto);
        private static JavaScriptSerializer Serializador() => new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
    }
}
