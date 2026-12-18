using System.Security.Cryptography;
using Confluxor.Worker.Inference;

var receipt = "verified enrollment receipt"u8;
var lowercase = Convert.ToHexStringLower(SHA256.HashData(receipt));
var uppercase = DedicatedProviderSender.Digest(receipt.ToArray());

if (lowercase == uppercase ||
    PersonalProviderEnrollment.NormalizePin(lowercase) != uppercase ||
    PersonalProviderEnrollment.NormalizePin(uppercase) != uppercase ||
    PersonalProviderEnrollment.ReceiptPin(receipt) != lowercase)
    throw new InvalidOperationException("Enrollment pins do not round-trip between Host and Worker.");

foreach (var malformed in new[] { lowercase[..^1], "g" + lowercase[1..] })
{
    try
    {
        PersonalProviderEnrollment.NormalizePin(malformed);
        throw new InvalidOperationException("Enrollment accepted a malformed pin.");
    }
    catch (InvalidDataException) { }
}

Console.WriteLine("Passed 5 enrollment digest checks.");
