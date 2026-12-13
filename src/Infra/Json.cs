using System.IO;
using System.Runtime.Serialization.Json;

namespace Toolkit
{
    internal static class Json
    {
        public static void Write<T>(string path, T value)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // Пишем во временный файл и подменяем: File.Create по самому профилю обнуляет его
            // сразу, и сбой или убитый посреди записи процесс оставлял профиль пустым (0 байт).
            string temp = path + ".tmp";
            try
            {
                using (FileStream fs = File.Create(temp))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
                    serializer.WriteObject(fs, value);
                    fs.Flush(true);
                }

                // Проверяем сериализацию до замены эталона и содержимое после записи.
                Read<T>(temp);
                byte[] expected = File.ReadAllBytes(temp);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                if (!Bytes.Equal(expected, File.ReadAllBytes(path)))
                    throw new IOException("Проверка записи не пройдена: " + path);
            }
            catch
            {
                try { File.Delete(temp); } catch { }
                throw;
            }
        }

        public static T Read<T>(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            {
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
                return (T)serializer.ReadObject(fs);
            }
        }
    }

    internal static class Bytes
    {
        public static bool Equal(byte[] left, byte[] right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;
            if (left.Length != right.Length) return false;

            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i]) return false;
            }

            return true;
        }
    }
}
