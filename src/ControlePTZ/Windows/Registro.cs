using System;
using System.IO;
using System.Text;

namespace ControlePTZ.Windows
{
    /// <summary>Diário curto para descobrir depois o que aconteceu durante um culto.</summary>
    internal sealed class Registro
    {
        private const int Limite = 300 * 1024;
        private readonly string _arquivo;
        private readonly object _trava = new object();

        public Registro(string pasta)
        {
            Directory.CreateDirectory(pasta);
            _arquivo = Path.Combine(pasta, "registro.txt");
        }

        public void Escrever(string texto)
        {
            lock (_trava)
            {
                try
                {
                    var arquivo = new FileInfo(_arquivo);
                    if (arquivo.Exists && arquivo.Length > Limite)
                    {
                        File.Copy(_arquivo, _arquivo + ".anterior", true);
                        File.Delete(_arquivo);
                    }
                    File.AppendAllText(_arquivo, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {texto}\r\n", new UTF8Encoding(false));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }
    }
}
