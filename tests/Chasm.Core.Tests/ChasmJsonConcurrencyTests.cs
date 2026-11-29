using System.Reflection;
using System.Reflection.Emit;
using Chasm.Core.Content;
using Chasm.Core.Serialization;

namespace Chasm.Core.Tests;

public class ChasmJsonConcurrencyTests
{
    /// <summary>
    /// Registering assemblies while other threads read DefTypes / polymorphic subtypes must never
    /// throw "Collection was modified" (xUnit runs test classes in parallel against shared statics).
    /// </summary>
    [Fact]
    public void Registering_assemblies_while_reading_type_caches_is_thread_safe()
    {
        // Empty dynamic assemblies contribute no types, so registering them doesn't affect other tests.
        var extra = Enumerable.Range(0, 200)
            .Select(i => (Assembly)AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName($"ChasmConcurrencyProbe{i}_{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run))
            .ToArray();

        using var done = new CancellationTokenSource();
        using var started = new CountdownEvent(4);
        var readers = Enumerable.Range(0, 4).Select(r => Task.Factory.StartNew(() =>
        {
            started.Signal();
            while (!done.IsCancellationRequested)
            {
                Assert.NotEmpty(DefRegistry.DefTypes);
                _ = PolymorphicTypes.ConcreteSubtypes(typeof(Def));
                _ = ChasmJson.Options;
            }
        }, TaskCreationOptions.LongRunning)).ToArray();

        started.Wait();
        foreach (var asm in extra)
        {
            ChasmJson.RegisterAssembly(asm);
            Thread.SpinWait(2000);
        }
        done.Cancel();
        Task.WaitAll(readers);

        Assert.All(extra, a => Assert.Contains(a, ChasmJson.Assemblies));
    }
}
