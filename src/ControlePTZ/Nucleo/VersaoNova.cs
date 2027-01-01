using System;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;

namespace ControlePTZ.Nucleo
{
    /// <summary>Pergunta ao GitHub qual é a última versão publicada. Vai só a pergunta: nada da igreja, da câmera nem do computador.</summary>
    internal static class VersaoNova
    {
        public const string Pagina = "https://github.com/BrenoAissa/controle-ptz/releases/latest";
        private const string Endereco = "https://api.github.com/repos/BrenoAissa/controle-ptz/releases/latest";
        private const int Espera = 8000;

        /// <returns>Nulo sem internet ou se a resposta não for a que se esperava.</returns>
        public static string Perguntar(string onde = Endereco)
        {
            try
            {
                var pedido = (HttpWebRequest)WebRequest.Create(onde);
                pedido.UserAgent = "ControlePTZ"; // o GitHub só responde a quem diz um nome
                pedido.Timeout = pedido.ReadWriteTimeout = Espera;
                using (WebResponse resposta = pedido.GetResponse())
                using (var leitor = new StreamReader(resposta.GetResponseStream()))
                {
                    Match versao = Regex.Match(leitor.ReadToEnd(), @"""tag_name""\s*:\s*""v?(\d+(\.\d+){1,3})""");
                    return versao.Success ? versao.Groups[1].Value : null;
                }
            }
            catch (Exception e) when (e is WebException || e is IOException) { return null; }
        }

        public static bool EMaisNova(string publicada, string nossa) => Version.TryParse(publicada, out Version delas) && Version.TryParse(nossa, out Version esta) && delas > esta;
    }
}
