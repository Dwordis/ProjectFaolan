using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Importer.Cli;
using Microsoft.EntityFrameworkCore;
using Faolan.Tests.Support;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     An import run keeps what is already in the database: a module may add rows and fill empty fields, but a value
	///     it changes and a row it deletes are put back, unless the run is given <c>--allow-overwrite</c>.
	/// </summary>
	public class KeepExistingGuardTests
	{
		[Fact]
		public async Task ARun_KeepsExistingValuesAndRows_AndTakesNewRowsAndFills()
		{
			await WithDatabase(async db =>
			{
				await Seed(db);

				await ImportRunner.RunAsync(Context(db, false), [new ClobberingModule()]);

				var maps = await Maps(db);
				Assert.Equal(("Kept", 10), maps[1]);   // changed name and blanked number put back
				Assert.Equal(("Filled", 25), maps[2]); // an empty number may be filled
				Assert.Equal(("Deleted", 5), maps[3]); // a deleted row comes back
				Assert.Equal(("New", 1), maps[4]);     // a new row stays
			});
		}

		[Fact]
		public async Task ARun_WithAllowOverwrite_KeepsTheModulesChanges()
		{
			await WithDatabase(async db =>
			{
				await Seed(db);

				await ImportRunner.RunAsync(Context(db, true), [new ClobberingModule()]);

				var maps = await Maps(db);
				Assert.Equal(("Clobbered", 0), maps[1]);
				Assert.False(maps.ContainsKey(3));
				Assert.Equal(("New", 1), maps[4]);
			});
		}

		private static async Task Seed(DatabaseContext db)
		{
			db.Maps.AddRange(
				new Map { Id = 1, Name = "Kept", PopulationCap = 10 },
				new Map { Id = 2, Name = "Filled", PopulationCap = 0 },
				new Map { Id = 3, Name = "Deleted", PopulationCap = 5 });
			await db.SaveChangesAsync(TestContext.Current.CancellationToken);
			db.ChangeTracker.Clear();
		}

		private static async Task<Dictionary<uint, (string, int)>> Maps(DatabaseContext db)
		{
			db.ChangeTracker.Clear();
			return (await db.Maps.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken))
				.ToDictionary(m => m.Id, m => (m.Name, m.PopulationCap));
		}

		/// <summary>A module that does everything an import may do to existing rows: change, blank, fill, delete, add.</summary>
		private sealed class ClobberingModule : IImportModule
		{
			public IReadOnlyList<string> DependsOn => [];
			public IReadOnlySet<WriteMode> SupportedModes => new HashSet<WriteMode> { WriteMode.Upsert };
			public ImportSource Source => ImportSource.Db;
			public string Description => "test";
			public string Name => "clobber";

			public async Task<ImportResult> RunAsync(ImportContext ctx)
			{
				var maps = await ctx.Db.Maps.ToDictionaryAsync(m => m.Id);
				maps[1].Name = "Clobbered";
				maps[1].PopulationCap = 0;
				maps[2].PopulationCap = 25;
				ctx.Db.Maps.Remove(maps[3]);
				ctx.Db.Maps.Add(new Map { Id = 4, Name = "New", PopulationCap = 1 });
				await ctx.Db.SaveChangesAsync();
				return new ImportResult("done");
			}
		}

		private static ImportContext Context(DatabaseContext db, bool allowOverwrite) => new ImportContext
		{
			Db = db,
			CreateCaptures = [],
			Captures = [],
			RawPackets = [],
			CapturesDir = "",
			RdbProxyBase = null,
			AllowOverwrite = allowOverwrite,
			Out = TextWriter.Null
		};

		private static async Task WithDatabase(Func<DatabaseContext, Task> body)
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-keepguard-{Guid.NewGuid():N}.db");
			try
			{
				await using var db = new DatabaseContext(TestDb.Options(dbPath));
				await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
				await body(db);
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}
	}
}
