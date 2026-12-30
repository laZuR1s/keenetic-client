using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace KeeneticClients;

// Bouncy Castle also provides SHA3 on Windows versions without native SHA3 support.
internal sealed class Ndw4Keys : IDisposable
{
    private readonly byte[] client, stored, server;

    internal Ndw4Keys(string password, byte[] salt, int iterations, int memoryKiB)
    {
        var parameters = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
            .WithVersion(Argon2Parameters.Version13).WithSalt(salt).WithParallelism(1)
            .WithIterations(iterations).WithMemoryAsKB(memoryKiB).Build();
        var input = Encoding.UTF8.GetBytes(password);
        var salted = new byte[64];
        try
        {
            var generator = new Argon2BytesGenerator();
            generator.Init(parameters);
            generator.GenerateBytes(input, salted);
            client = Mac(salted, "NDW4 Interactive Client Key");
            server = Mac(salted, "NDW4 Interactive Server Key");
            var hash = new Sha3Digest(512);
            hash.BlockUpdate(client, 0, client.Length);
            stored = new byte[64];
            hash.DoFinal(stored, 0);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
            CryptographicOperations.ZeroMemory(salted);
            parameters.Clear();
        }
    }

    private static byte[] Mac(byte[] key, string text)
    {
        var mac = new HMac(new Sha3Digest(512));
        mac.Init(new KeyParameter(key));
        var input = Encoding.UTF8.GetBytes(text);
        mac.BlockUpdate(input, 0, input.Length);
        var result = new byte[64];
        mac.DoFinal(result, 0);
        return result;
    }

    internal string Proof(string message)
    {
        var proof = Mac(stored, message);
        try
        {
            for (var i = 0; i < proof.Length; i++) proof[i] ^= client[i];
            return Convert.ToBase64String(proof);
        }
        finally { CryptographicOperations.ZeroMemory(proof); }
    }

    internal bool Verify(string message, byte[] signature)
    {
        var expected = Mac(server, message);
        try { return CryptographicOperations.FixedTimeEquals(expected, signature); }
        finally { CryptographicOperations.ZeroMemory(expected); }
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(client);
        CryptographicOperations.ZeroMemory(stored);
        CryptographicOperations.ZeroMemory(server);
    }
}
