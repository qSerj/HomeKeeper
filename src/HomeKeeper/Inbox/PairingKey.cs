using System.Security.Cryptography;
using System.Text;

namespace HomeKeeper.Inbox;

internal static class PairingKey
{
    public static string LoadOrCreate(string root, string directory)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, name + ".key");
        try
        {
            string key = File.ReadAllText(file);
            if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Ключ сопряжения повреждён.");
            return key;
        }
        catch (FileNotFoundException)
        {
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            string temporary = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                Warehouse.WriteNewFile(temporary, key);
                File.Move(temporary, file);
                return key;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }
}
