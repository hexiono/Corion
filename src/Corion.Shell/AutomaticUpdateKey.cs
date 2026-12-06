namespace Corion.Shell;

// Public half of the update-manifest key (the private half is only on the release PC, see
// tools/update-signing). Shared by Corion and CorionUpdater.exe so both trust the same key.
internal static class AutomaticUpdateKey
{
    internal const string ManifestPublicKey =
        "-----BEGIN PUBLIC KEY-----\n" +
        "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA0mgJy4gxONLw2TYSDOCz\n" +
        "Zq+jucKAyPHYZjfv8JcynO6Bu1IvNgVQuV3O9OiU6/jl52SwgHDcYgjgeBagHFae\n" +
        "FDfUsBVDdlx6F1+5vjVq2h0gDmakkUKh3vDa4SmckZzoOhbqigshEHXJ+S8k8fan\n" +
        "2mrSpxAKCs7QjYOgVMxYwC7GFSafZhLDMB4e26kr9tnOk2pzu/d6s/8k0fn8HTcs\n" +
        "4qKTTyjPd8/oV4xzUDz/ZEq3K/KAJh50ViSf0atNIoJy8GBeXqhCPmSOyxHjr51r\n" +
        "3bJOTNd+tUu7Dz4jSngOa/f6um6oA69/1u8cYm0wtrC+HUTW1gqqxoOygPfWwsN2\n" +
        "pwrefcJza+qvUi+epHuA13T35s6Q1MoaYgCgRuljod/b74SAzGpGbVDUdcnqxmsr\n" +
        "ILlWWcPSUXBNxY1iM1H5X1lUJPubofbljPi83oy0v3su/MFMJbzKgyOiWkvn+LGx\n" +
        "cIGKo/1v7+2lqrB+XaDMQJm/3WzNBvuWJlpl1/pS/EJ1AgMBAAE=\n" +
        "-----END PUBLIC KEY-----\n";
}
