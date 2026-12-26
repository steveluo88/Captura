namespace Captura.Windows
{
    public class WindowsSettings : PropertyStore
    {
        public bool CaptureWindowInBackground
        {
            get => Get(true);
            set => Set(value);
        }

        public bool UseGdi
        {
            get => Get(false);
            set => Set(value);
        }
    }
}
