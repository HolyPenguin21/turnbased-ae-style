#if UNITY_INCLUDE_TESTS
using System;
using Game.Core;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S05: the profile root is persistentDataPath unless a Dev instance chose its own folder.
    public sealed class ProfileStorageTests
    {
        [TearDown] public void TearDown() => ProfileStorage.ResetForTests();

        [Test] public void DefaultIsPersistentDataPath()
        {
            ProfileStorage.ResetForTests();
            Assert.That(ProfileStorage.Root, Is.EqualTo(UnityEngine.Application.persistentDataPath));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("..")]
        [TestCase("a/b")]
        [TestCase("a\\b")]
        public void DevProfileRejectsIdsThatAreNotAFolderName(string mpid)
        {
            Assert.Throws<ArgumentException>(() => ProfileStorage.UseDevProfile(mpid));
        }
    }
}
#endif
