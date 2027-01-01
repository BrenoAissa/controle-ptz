using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ControlePTZ.Motor.Usb
{
    /// <summary>
    /// Acha as câmeras do Windows e abre só os controles delas. O filtro é criado, mas nenhum grafo
    /// de vídeo é montado: a imagem continua livre para o OBS.
    /// </summary>
    public static class DirectShow
    {
        private static readonly Guid Enumerador = new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
        private static readonly Guid EntradasDeVideo = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
        private static readonly Guid Desconhecido = new Guid("00000000-0000-0000-C000-000000000046");
        private static readonly Guid FiltroBase = new Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770");

        public static IList<DispositivoVideo> Listar()
        {
            var lista = new List<DispositivoVideo>();
            Percorrer((moniker, dispositivo) => { lista.Add(dispositivo); return false; });
            return lista;
        }

        public static IControlesUsb Abrir(string caminho)
        {
            IControlesUsb aberto = null;
            Percorrer((moniker, dispositivo) =>
            {
                if (!string.Equals(dispositivo.Caminho, caminho, StringComparison.OrdinalIgnoreCase)) return false;
                aberto = new ControlesDirectShow(dispositivo, Vincular(moniker));
                return true;
            });
            return aberto ?? throw new CameraException("A câmera não está ligada neste computador.");
        }

        private static object Vincular(IMoniker moniker)
        {
            // Há máquinas em que pedir IBaseFilter devolve E_NOINTERFACE e pedir IUnknown funciona.
            Exception erro = null;
            foreach (Guid interfacePedida in new[] { Desconhecido, FiltroBase })
            {
                Guid iid = interfacePedida;
                try
                {
                    moniker.BindToObject(null, null, ref iid, out object filtro);
                    if (filtro is IAMCameraControl || filtro is IAMVideoProcAmp) return filtro;
                    if (filtro != null) Marshal.ReleaseComObject(filtro);
                }
                catch (Exception e) when (e is COMException || e is InvalidCastException) { erro = e; }
            }
            throw new CameraException("O Windows não abriu os controles desta câmera" + (erro == null ? "." : $" (0x{erro.HResult:X8})."));
        }

        private static void Percorrer(Func<IMoniker, DispositivoVideo, bool> visitar)
        {
            var enumerador = (ICreateDevEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(Enumerador, true));
            try
            {
                Guid categoria = EntradasDeVideo;
                if (enumerador.CreateClassEnumerator(ref categoria, out IEnumMoniker monikers, 0) != 0 || monikers == null) return;
                try
                {
                    var um = new IMoniker[1];
                    while (monikers.Next(1, um, IntPtr.Zero) == 0)
                    {
                        try { if (visitar(um[0], Descrever(um[0]))) return; }
                        finally { Marshal.ReleaseComObject(um[0]); }
                    }
                }
                finally { Marshal.ReleaseComObject(monikers); }
            }
            finally { Marshal.ReleaseComObject(enumerador); }
        }

        private static DispositivoVideo Descrever(IMoniker moniker)
        {
            Guid iid = typeof(IPropertyBag).GUID;
            moniker.BindToStorage(null, null, ref iid, out object objeto);
            try
            {
                var propriedades = (IPropertyBag)objeto;
                return new DispositivoVideo { Nome = Texto(propriedades, "FriendlyName"), Caminho = Texto(propriedades, "DevicePath") };
            }
            finally { Marshal.ReleaseComObject(objeto); }
        }

        private static string Texto(IPropertyBag propriedades, string nome)
        {
            object valor = null;
            return propriedades.Read(nome, ref valor, IntPtr.Zero) >= 0 ? valor as string ?? "" : "";
        }

        private sealed class ControlesDirectShow : IControlesUsb
        {
            private const int SemInterface = unchecked((int)0x80004002);

            /// <summary>KSPROPERTY_CAMERACONTROL_S ocupa 40 bytes em 64 bits; com 36 o driver recusa (0x8007007A).</summary>
            private const int TamanhoDoPedido = 40;
            private const int PedidoDeEscrita = 2;
            private static readonly Guid ConjuntoCamera = typeof(IAMCameraControl).GUID;

            private readonly DispositivoVideo _dispositivo;
            private readonly IAMCameraControl _camera;
            private readonly IAMVideoProcAmp _imagem;
            private readonly IKsPropertySet _direto;
            private object _filtro;

            public ControlesDirectShow(DispositivoVideo dispositivo, object filtro)
            {
                _dispositivo = dispositivo;
                _filtro = filtro;
                _camera = filtro as IAMCameraControl;
                _imagem = filtro as IAMVideoProcAmp;
                _direto = filtro as IKsPropertySet;
            }

            public string Nome => _dispositivo.Nome;

            public bool Presente => Listar().Any(d => string.Equals(d.Caminho, _dispositivo.Caminho, StringComparison.OrdinalIgnoreCase));

            public int Faixa(bool imagem, int id, out int min, out int max, out int passo, out int padrao, out int capacidades)
            {
                min = max = passo = padrao = capacidades = 0;
                if (imagem) return _imagem == null ? SemInterface : _imagem.GetRange(id, out min, out max, out passo, out padrao, out capacidades);
                return _camera == null ? SemInterface : _camera.GetRange(id, out min, out max, out passo, out padrao, out capacidades);
            }

            public int Ler(bool imagem, int id, out int valor, out int bandeiras)
            {
                valor = bandeiras = 0;
                if (imagem) return _imagem == null ? SemInterface : _imagem.Get(id, out valor, out bandeiras);
                return _camera == null ? SemInterface : _camera.Get(id, out valor, out bandeiras);
            }

            public int Definir(bool imagem, int id, int valor, int bandeiras)
            {
                if (imagem) return _imagem == null ? SemInterface : _imagem.Set(id, valor, bandeiras);
                return _camera == null ? SemInterface : _camera.Set(id, valor, bandeiras);
            }

            public int DefinirDireto(int id, int valor, int bandeiras, int segundo)
            {
                if (_direto == null) return SemInterface;
                Guid conjunto = ConjuntoCamera;
                IntPtr pedido = Marshal.AllocHGlobal(TamanhoDoPedido);
                try
                {
                    Marshal.Copy(new byte[TamanhoDoPedido], 0, pedido, TamanhoDoPedido);
                    Marshal.Copy(conjunto.ToByteArray(), 0, pedido, 16);
                    Marshal.WriteInt32(pedido, 16, id);
                    Marshal.WriteInt32(pedido, 20, PedidoDeEscrita);
                    Marshal.WriteInt32(pedido, 24, valor);
                    Marshal.WriteInt32(pedido, 28, bandeiras);
                    Marshal.WriteInt32(pedido, 36, segundo);
                    return _direto.Set(ref conjunto, id, IntPtr.Zero, 0, pedido, TamanhoDoPedido);
                }
                finally { Marshal.FreeHGlobal(pedido); }
            }

            public void Dispose()
            {
                object filtro = _filtro;
                _filtro = null;
                if (filtro != null) Marshal.FinalReleaseComObject(filtro);
            }
        }

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig] int CreateClassEnumerator([In] ref Guid categoria, out IEnumMoniker monikers, int opcoes);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string nome, [In, Out, MarshalAs(UnmanagedType.Struct)] ref object valor, IntPtr erros);
            [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string nome, [In, MarshalAs(UnmanagedType.Struct)] ref object valor);
        }

        [ComImport, Guid("C6E13370-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAMCameraControl
        {
            [PreserveSig] int GetRange(int id, out int min, out int max, out int passo, out int padrao, out int capacidades);
            [PreserveSig] int Set(int id, int valor, int bandeiras);
            [PreserveSig] int Get(int id, out int valor, out int bandeiras);
        }

        [ComImport, Guid("C6E13360-30AC-11D0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAMVideoProcAmp
        {
            [PreserveSig] int GetRange(int id, out int min, out int max, out int passo, out int padrao, out int capacidades);
            [PreserveSig] int Set(int id, int valor, int bandeiras);
            [PreserveSig] int Get(int id, out int valor, out int bandeiras);
        }

        [ComImport, Guid("31EFAC30-515C-11D0-A9AA-00AA0061BE93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IKsPropertySet
        {
            [PreserveSig] int Set([In] ref Guid conjunto, int id, IntPtr instancia, int tamanhoDaInstancia, IntPtr dados, int tamanho);
            [PreserveSig] int Get([In] ref Guid conjunto, int id, IntPtr instancia, int tamanhoDaInstancia, IntPtr dados, int tamanho, out int devolvidos);
            [PreserveSig] int QuerySupported([In] ref Guid conjunto, int id, out int suporte);
        }
    }
}
