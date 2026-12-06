using System;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.GameServer.CreateFlow;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The editor's answer to a <c>ChangeSex</c> pick, against the retail records of the "1-10 barbarian" create
	///     (Male Template <c>0x000469FA</c>, Female Template <c>0x000469FB</c>).
	/// </summary>
	public class CreateEditorSexChoiceTests
	{
		private const uint CapturedMale = 0x000469FA;
		private const uint CapturedFemale = 0x000469FB;

		[Fact]
		public void AMalePick_TurnsTheMaleTemplateToTheCamera_AndStandsHimUp()
		{
			// Frame 898, the answer to ChangeSex 2 - the Male Template's third behaviour command.
			Assert.Equal(
			[
				"96c467400000c350000469fa00004385599a40bd91694392cccd024385599a40bd91694392cccd00000000bf3504f2000000003f3504f40000",
				"96c467400000c350000469fb00004384299a40c06724438a8e98024384299a40c06724438a8e9800000000333bbd2e000000003f8000000000",
				"642cd3d60000c350000469fa0004000000050000000a08f7a306180328183000"
			],
				CreateEditorBursts.SexChoiceReply(Sex.Male, 3, CapturedMale, CapturedFemale).Select(Convert.ToHexStringLower));
		}

		[Fact]
		public void AFemalePick_StopsAndTurnsBackBothTemplates_AndSeatsTheMaleTemplateAgain()
		{
			// Frames 908-909, the answer to ChangeSex 3 - the Male Template's fourth behaviour command.
			Assert.Equal(
			[
				"d751ebb40000c350000469fa004385599a40bd91694392cccd0000000000000000000000003f800000",
				"96c467400000c350000469fa00004385599a40bd91694392cccd024385599a40bd91694392cccd00000000333bbd2e000000003f8000000000",
				"d751ebb40000c350000469fb004384299a40c06724438a8e980000000000000000000000003f800000",
				"96c467400000c350000469fb00004384299a40c06724438a8e98024384299a40c06724438a8e9800000000333bbd2e000000003f8000000000",
				"642cd3d60000c350000469fa0004000000050000000a08d39e05180428183000"
			], CreateEditorBursts.SexChoiceReply(Sex.Female, 4, CapturedMale, CapturedFemale).Select(Convert.ToHexStringLower));
		}
	}
}
