using ThreeDeeRoomTags.Tagging;
using Xunit;

namespace ThreeDeeRoomTags.Workflow.Tests
{
    /// <summary>
    /// What a run decides to do, before it does any of it.
    ///
    /// These are the rules that decide whether somebody's model gets a tag, a moved tag, or
    /// nothing — and until the planner was pulled out of the placement loop, none of them
    /// could be checked without a running Revit.
    /// </summary>
    public class TagPlannerTests
    {
        private static SpatialElementSnapshot Room(
            string id,
            string name = "Office",
            string number = "101",
            bool placed = true,
            double area = 120,
            string link = null)
        {
            return new SpatialElementSnapshot
            {
                SourceId = id,
                LinkInstanceId = link,
                Name = name,
                Number = number,
                IsPlaced = placed,
                Point = new TagPoint(1, 2, 3),
                Area = area
            };
        }

        private static ExistingTagSnapshot Tag(
            string tagId,
            string storedSourceId,
            bool editable = true,
            bool sourceMissing = false,
            string sourceLinkInstanceId = null)
        {
            return new ExistingTagSnapshot
            {
                TagId = tagId,
                StoredSourceId = storedSourceId,
                SourceLinkInstanceId = sourceLinkInstanceId,
                IsEditable = editable,
                SourceMissing = sourceMissing
            };
        }

        /// <summary>What a tag for an element read through a link instance carries.</summary>
        private static string StoredFor(string sourceId, string link) =>
            new TagSourceIdentity(sourceId, link).ToStoredValue();

        private static List<ExistingTagSnapshot> NoTags() => new List<ExistingTagSnapshot>();

        [Fact]
        public void PlacesATagForAValidRoomWithNothingAlreadyThere()
        {
            var plan = TagPlanner.Plan(new[] { Room("room-1") }, NoTags(), updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Create, operation.Kind);
            Assert.Equal("room-1", operation.Source.SourceId);
        }

        [Fact]
        public void UpdatesTheTagThatCarriesAMatchingSourceId()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Update, operation.Kind);
            Assert.Equal("tag-a", operation.ExistingTagId);
        }

        /// <summary>
        /// The update path reads the element back off the operation to move and rewrite the
        /// tag, so an update that lost it would only fail inside Revit. Both ways of reaching
        /// an update — an exact match and a legacy adoption — are covered.
        /// </summary>
        [Fact]
        public void AnUpdateCarriesTheElementItIsFor()
        {
            var sources = new[] { Room("room-1"), Room("room-2", link: "link-A") };

            var plan = TagPlanner.Plan(
                sources,
                new[] { Tag("tag-a", "room-1"), Tag("tag-legacy", "room-2") },
                updateExisting: true);

            Assert.Equal(2, plan.Operations.Count);
            Assert.All(plan.Operations, o => Assert.Equal(TagOperationKind.Update, o.Kind));
            Assert.Same(sources[0], plan.Operations[0].Source);
            Assert.Same(sources[1], plan.Operations[1].Source);
        }

        /// <summary>
        /// With updating off, the dialog promises "a fresh set every time" — so a matching tag
        /// is not adopted even though one exists.
        /// </summary>
        [Fact]
        public void CreatesRatherThanUpdatesWhenUpdatingIsOff()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: false);

            Assert.Equal(TagOperationKind.Create, Assert.Single(plan.Operations).Kind);
        }

        /// <summary>
        /// Somebody else owns the tag, or it has moved on in central. Placing a replacement on
        /// top would leave the model with two tags for one room, so nothing is done and the
        /// skip is reported.
        /// </summary>
        [Fact]
        public void SkipsAndReportsATagOwnedBySomebodyElse()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", "room-1", editable: false) },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Skip, operation.Kind);
            Assert.Equal(SkipReason.NotEditable, operation.Reason);
        }

        /// <summary>
        /// Skipping a tag it may not edit must not use that tag up. If it did, a second element
        /// with the same identity would find nothing left to match and place a new tag on top
        /// of the one the first was told to leave alone.
        /// </summary>
        [Fact]
        public void ASecondElementWithTheSameIdentityDoesNotGetPastATagItMayNotEdit()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1"), Room("room-1") },
                new[] { Tag("tag-a", "room-1", editable: false) },
                updateExisting: true);

            Assert.Equal(2, plan.Operations.Count);
            Assert.All(plan.Operations, o =>
            {
                Assert.Equal(TagOperationKind.Skip, o.Kind);
                Assert.Equal(SkipReason.NotEditable, o.Reason);
            });
        }

        [Fact]
        public void SkipsAnUnplacedElement()
        {
            var plan = TagPlanner.Plan(new[] { Room("room-1", placed: false) }, NoTags(), updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Skip, operation.Kind);
            Assert.Equal(SkipReason.NotPlaced, operation.Reason);
        }

        /// <summary>A skip is reported against the element it is about.</summary>
        [Fact]
        public void ASkipCarriesTheElementItIsFor()
        {
            var room = Room("room-1", placed: false);

            var plan = TagPlanner.Plan(new[] { room }, NoTags(), updateExisting: true);

            Assert.Same(room, Assert.Single(plan.Operations).Source);
        }

        [Theory]
        [InlineData(null, "101")]
        [InlineData("", "101")]
        [InlineData("   ", "101")]
        [InlineData("Office", null)]
        [InlineData("Office", "")]
        [InlineData("Office", "  ")]
        public void SkipsAnElementWithNothingToPutInTheTag(string name, string number)
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", name: name, number: number) },
                NoTags(),
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Skip, operation.Kind);
            Assert.Equal(SkipReason.MissingNameOrNumber, operation.Reason);
        }

        /// <summary>
        /// An unplaced element is rejected before its name is looked at. Pinned because the
        /// order decides which reason the user is told, and an unplaced room with a blank name
        /// is a real thing to find in a model.
        /// </summary>
        [Fact]
        public void PrefersTheUnplacedReasonOverTheBlankNameReason()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", name: null, placed: false) },
                NoTags(),
                updateExisting: true);

            Assert.Equal(SkipReason.NotPlaced, Assert.Single(plan.Operations).Reason);
        }

        /// <summary>
        /// A tag whose id parameter was removed or never filled in reads back as null. It
        /// matches nothing, and two such tags must not collide with each other.
        /// </summary>
        [Fact]
        public void IgnoresTagsThatCarryNoSourceId()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", null), Tag("tag-b", "") },
                updateExisting: true);

            Assert.Equal(TagOperationKind.Create, Assert.Single(plan.Operations).Kind);
        }

        /// <summary>
        /// Two tags claiming one room is a broken model, but it is one that exists. The first
        /// is adopted, which is what a linear search for the first match did.
        /// </summary>
        [Fact]
        public void AdoptsTheFirstOfTwoTagsClaimingTheSameRoom()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-first", "room-1"), Tag("tag-second", "room-1") },
                updateExisting: true);

            Assert.Equal("tag-first", Assert.Single(plan.Operations).ExistingTagId);
        }

        /// <summary>
        /// The mirror of the case above: two elements with one identity and only one tag. One
        /// tag cannot be moved to two places, so the first updates it and the second gets its
        /// own. Covered for a host element and for a full linked identity, which take the same
        /// exact-match path.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData("link-A")]
        public void DoesNotUpdateOneTagForTwoElementsWithTheSameIdentity(string link)
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: link), Room("room-1", link: link) },
                new[] { Tag("tag-a", StoredFor("room-1", link)) },
                updateExisting: true);

            Assert.Equal(2, plan.Operations.Count);
            Assert.Equal(TagOperationKind.Update, plan.Operations[0].Kind);
            Assert.Equal("tag-a", plan.Operations[0].ExistingTagId);
            Assert.Equal(TagOperationKind.Create, plan.Operations[1].Kind);
            Assert.Null(plan.Operations[1].ExistingTagId);
        }

        [Fact]
        public void DecidesEachElementIndependently()
        {
            var plan = TagPlanner.Plan(
                new[]
                {
                    Room("room-1"),
                    Room("room-2", placed: false),
                    Room("room-3"),
                    Room("room-4", number: "")
                },
                new[] { Tag("tag-c", "room-3") },
                updateExisting: true);

            Assert.Equal(4, plan.Operations.Count);
            Assert.Equal(TagOperationKind.Create, plan.Operations[0].Kind);
            Assert.Equal(SkipReason.NotPlaced, plan.Operations[1].Reason);
            Assert.Equal(TagOperationKind.Update, plan.Operations[2].Kind);
            Assert.Equal(SkipReason.MissingNameOrNumber, plan.Operations[3].Reason);
        }

        /// <summary>
        /// An unbounded or redundant room reports zero area but is placed and carries the name
        /// and number Revit assigned it, so it is tagged. The dialog's warning says these
        /// "cannot be tagged", which is not what happens — pinned here so the two are settled
        /// deliberately rather than drifting apart again.
        /// </summary>
        [Fact]
        public void TagsAPlacedRoomWithNoArea()
        {
            var plan = TagPlanner.Plan(new[] { Room("room-1", area: 0) }, NoTags(), updateExisting: true);

            Assert.Equal(TagOperationKind.Create, Assert.Single(plan.Operations).Kind);
        }

        // ------------------------------------------------------------------------------
        // Source identity: the defect this whole change exists for.
        // ------------------------------------------------------------------------------

        /// <summary>
        /// REGRESSION, finding TAG-01.
        ///
        /// One linked file placed twice. Both placements hand back the same room, with the
        /// same element id, because they share one link document. Tagging the second used to
        /// find the first's tags and drag them across — leaving the first placement untagged,
        /// on every run, with nothing reported.
        /// </summary>
        [Fact]
        public void DoesNotStealTheTagsOfAnotherPlacementOfTheSameLink()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-B") },
                new[] { Tag("tag-for-A", StoredFor("room-1", "link-A")) },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Create, operation.Kind);
            Assert.Null(operation.ExistingTagId);
        }

        [Fact]
        public void UpdatesTheTagBelongingToItsOwnLinkInstance()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-B") },
                new[]
                {
                    Tag("tag-for-A", StoredFor("room-1", "link-A")),
                    Tag("tag-for-B", StoredFor("room-1", "link-B"))
                },
                updateExisting: true);

            Assert.Equal("tag-for-B", Assert.Single(plan.Operations).ExistingTagId);
        }

        /// <summary>
        /// A host element and a linked element that happen to share an id are still two
        /// different things. This is the same guarantee as above, from the other direction.
        /// </summary>
        [Fact]
        public void AHostElementDoesNotMatchALinkedTag()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-linked", StoredFor("room-1", "link-A")) },
                updateExisting: true);

            Assert.Equal(TagOperationKind.Create, Assert.Single(plan.Operations).Kind);
        }

        /// <summary>
        /// Matching reads the family's own link-instance parameter, so a tag identified purely
        /// by what a schedule would show still resolves to its own placement.
        /// </summary>
        [Fact]
        public void MatchesOnTheFamilyLinkParameterWhenItIsSet()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-B") },
                new[]
                {
                    Tag("tag-for-A", "room-1", sourceLinkInstanceId: "link-A"),
                    Tag("tag-for-B", "room-1", sourceLinkInstanceId: "link-B")
                },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Update, operation.Kind);
            Assert.Equal("tag-for-B", operation.ExistingTagId);
            Assert.False(operation.IsLegacyMigration);
        }

        /// <summary>
        /// A tag whose family records a different placement is not a legacy tag going spare,
        /// even though its composite value is a bare id.
        /// </summary>
        [Fact]
        public void DoesNotMigrateATagThatAlreadyNamesAnotherPlacement()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-B") },
                new[] { Tag("tag-for-A", "room-1", sourceLinkInstanceId: "link-A") },
                updateExisting: true);

            Assert.Equal(TagOperationKind.Create, Assert.Single(plan.Operations).Kind);
        }

        // ------------------------------------------------------------------------------
        // Migrating tags written before the link instance was part of the identity.
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Every tag in every model in the wild carries the bare element id. A linked run
        /// adopts one rather than placing a duplicate on top of it — otherwise upgrading would
        /// hand every existing user a second set of tags.
        /// </summary>
        [Fact]
        public void AdoptsALegacyTagForALinkedElementAndMarksItMigrated()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-A") },
                new[] { Tag("tag-legacy", "room-1") },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Update, operation.Kind);
            Assert.Equal("tag-legacy", operation.ExistingTagId);
            Assert.True(operation.IsLegacyMigration);
        }

        /// <summary>
        /// A legacy tag somebody else owns is left exactly as it is: not rewritten with the new
        /// identity, and not replaced by a second tag on top of it.
        /// </summary>
        [Fact]
        public void SkipsALegacyTagItMayNotEditRatherThanMigratingIt()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-A") },
                new[] { Tag("tag-legacy", "room-1", editable: false) },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Skip, operation.Kind);
            Assert.Equal(SkipReason.NotEditable, operation.Reason);
            Assert.Null(operation.ExistingTagId);
            Assert.False(operation.IsLegacyMigration);
        }

        /// <summary>
        /// Two legacy tags for one element: the first is adopted, as with exact matches. Pinned
        /// as the current behaviour; the open harden-spatial-tagging-workflow change proposes
        /// treating this as ambiguous instead, which would be a deliberate edit here.
        /// </summary>
        [Fact]
        public void AdoptsTheFirstOfTwoLegacyTagsForTheSameElement()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", link: "link-A") },
                new[] { Tag("legacy-first", "room-1"), Tag("legacy-second", "room-1") },
                updateExisting: true);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Update, operation.Kind);
            Assert.Equal("legacy-first", operation.ExistingTagId);
            Assert.True(operation.IsLegacyMigration);
        }

        /// <summary>
        /// A host tag's stored form has not changed, so adopting one is just an ordinary
        /// update — nothing is being migrated and the user should not be told it was.
        /// </summary>
        [Fact]
        public void AdoptingAHostTagIsNotAMigration()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: true);

            Assert.False(Assert.Single(plan.Operations).IsLegacyMigration);
        }

        /// <summary>
        /// The upgrade path, end to end. There is one legacy tag and the same link is placed
        /// twice; only one placement can honestly claim it, and the other gets its own tag
        /// rather than fighting over it.
        /// </summary>
        [Fact]
        public void OnlyOnePlacementCanClaimASingleLegacyTag()
        {
            var plan = TagPlanner.Plan(
                new[]
                {
                    Room("room-1", link: "link-A"),
                    Room("room-1", link: "link-B")
                },
                new[] { Tag("tag-legacy", "room-1") },
                updateExisting: true);

            Assert.Equal(2, plan.Operations.Count);
            Assert.Equal(TagOperationKind.Update, plan.Operations[0].Kind);
            Assert.True(plan.Operations[0].IsLegacyMigration);
            Assert.Equal(TagOperationKind.Create, plan.Operations[1].Kind);
        }

        [Fact]
        public void DoesNotAdoptALegacyTagTwiceInOneRun()
        {
            var plan = TagPlanner.Plan(
                new[]
                {
                    Room("room-1", link: "link-A"),
                    Room("room-1", link: "link-A")
                },
                new[] { Tag("tag-legacy", "room-1") },
                updateExisting: true);

            Assert.Equal(1, plan.Operations.Count(o => o.Kind == TagOperationKind.Update));
            Assert.Equal(1, plan.Operations.Count(o => o.Kind == TagOperationKind.Create));
        }

        // ------------------------------------------------------------------------------
        // Tags whose element is gone.
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Finding TAG-02. A deleted room leaves its tag behind, still saying what it said, as
        /// model geometry that gets exported into coordination models. Counted so the user is
        /// told; not deleted, because removing elements uninvited is not this tool's business.
        /// </summary>
        [Fact]
        public void CountsTagsWhoseElementIsGone()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[]
                {
                    Tag("tag-a", "room-1"),
                    Tag("tag-gone", "room-deleted", sourceMissing: true),
                    Tag("tag-also-gone", "room-also-deleted", sourceMissing: true)
                },
                updateExisting: true);

            Assert.Equal(2, plan.OrphanedTagCount);
        }

        /// <summary>
        /// A tag this run just updated has a live element in front of it, whatever the caller
        /// said — belt and braces against reporting a number that would badly mislead.
        /// </summary>
        [Fact]
        public void DoesNotCountATagItJustAdoptedAsAnOrphan()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", "room-1", sourceMissing: true) },
                updateExisting: true);

            Assert.Equal(0, plan.OrphanedTagCount);
        }

        /// <summary>
        /// REGRESSION, finding B-04.
        ///
        /// Deleting a room from a plan view does not delete it: Revit keeps it as "Not Placed",
        /// with the same UniqueId and no location. The document lookup still finds it, so the
        /// caller does not call its tag missing — and the planner skipped the room before
        /// looking for that tag. The tag sat at the old position with the old name and number
        /// and nothing was said. It is counted now, and left exactly where it is.
        /// </summary>
        [Fact]
        public void CountsTheTagOfARoomDeletedButStillInTheProject()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", placed: false) },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: true);

            Assert.Equal(1, plan.OrphanedTagCount);

            var operation = Assert.Single(plan.Operations);
            Assert.Equal(TagOperationKind.Skip, operation.Kind);
            Assert.Equal(SkipReason.NotPlaced, operation.Reason);
            Assert.Null(operation.ExistingTagId);
        }

        [Fact]
        public void CountsTheTagOfAnUnplacedLinkedRoomForItsOwnPlacement()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", placed: false, link: "link-A") },
                new[]
                {
                    Tag("tag-for-A", StoredFor("room-1", "link-A")),
                    Tag("tag-for-B", StoredFor("room-1", "link-B"))
                },
                updateExisting: true);

            Assert.Equal(1, plan.OrphanedTagCount);
        }

        /// <summary>
        /// Two tags for one unplaced room are two stale tags. Both are reported.
        /// </summary>
        [Fact]
        public void CountsEveryTagOfAnUnplacedRoom()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", placed: false) },
                new[] { Tag("tag-first", "room-1"), Tag("tag-second", "room-1") },
                updateExisting: true);

            Assert.Equal(2, plan.OrphanedTagCount);
        }

        /// <summary>
        /// One tag is one tag, however many reasons there are to report it.
        /// </summary>
        [Fact]
        public void DoesNotCountTheTagOfAnUnplacedRoomTwice()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", placed: false), Room("room-1", placed: false) },
                new[] { Tag("tag-a", "room-1", sourceMissing: true) },
                updateExisting: true);

            Assert.Equal(1, plan.OrphanedTagCount);
        }

        /// <summary>
        /// Whichever order the two arrive in, a tag a placed element has just adopted has a
        /// live element in front of it.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DoesNotCountATagClaimedByAPlacedElement(bool unplacedFirst)
        {
            var unplaced = Room("room-1", placed: false);
            var placed = Room("room-1");

            var plan = TagPlanner.Plan(
                unplacedFirst ? new[] { unplaced, placed } : new[] { placed, unplaced },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: true);

            Assert.Equal(0, plan.OrphanedTagCount);
            Assert.Equal("tag-a", Assert.Single(plan.Operations, o => o.Kind == TagOperationKind.Update).ExistingTagId);
        }

        /// <summary>
        /// Only an exact identity counts. A bare-id tag might be the host's own, or another
        /// placement's from before identities existed; it is not this run's to call stale.
        /// </summary>
        [Fact]
        public void DoesNotCountALegacyTagForAnUnplacedLinkedRoom()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", placed: false, link: "link-A") },
                new[] { Tag("tag-legacy", "room-1") },
                updateExisting: true);

            Assert.Equal(0, plan.OrphanedTagCount);
        }

        /// <summary>
        /// A room with a blank name or number is still there and still placed. Its tag is not
        /// for something that no longer exists, and saying so would be wrong.
        /// </summary>
        [Fact]
        public void DoesNotCountTheTagOfARoomWithABlankName()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", name: "") },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: true);

            Assert.Equal(0, plan.OrphanedTagCount);
            Assert.Equal(SkipReason.MissingNameOrNumber, Assert.Single(plan.Operations).Reason);
        }

        /// <summary>
        /// With updating off, existing tags are not this run's concern.
        /// </summary>
        [Fact]
        public void DoesNotCountTheTagOfAnUnplacedRoomWhenUpdatingIsOff()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1", placed: false) },
                new[] { Tag("tag-a", "room-1") },
                updateExisting: false);

            Assert.Equal(0, plan.OrphanedTagCount);
        }

        [Fact]
        public void ReportsNoOrphansWhenNothingIsMissing()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { Tag("tag-a", "room-1"), Tag("tag-b", "room-2") },
                updateExisting: true);

            Assert.Equal(0, plan.OrphanedTagCount);
        }

        [Fact]
        public void ReturnsNothingForNoElements()
        {
            Assert.Empty(TagPlanner.Plan(new SpatialElementSnapshot[0], NoTags(), updateExisting: true).Operations);
            Assert.Empty(TagPlanner.Plan(null, NoTags(), updateExisting: true).Operations);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TreatsNoTagListAsNoTags(bool updateExisting)
        {
            var plan = TagPlanner.Plan(new[] { Room("room-1") }, null, updateExisting);

            Assert.Equal(TagOperationKind.Create, Assert.Single(plan.Operations).Kind);
            Assert.Equal(0, plan.OrphanedTagCount);
        }

        [Fact]
        public void IgnoresANullElement()
        {
            var room = Room("room-1");

            var plan = TagPlanner.Plan(new[] { null, room }, NoTags(), updateExisting: true);

            Assert.Same(room, Assert.Single(plan.Operations).Source);
        }

        /// <summary>
        /// A null in the tag list is passed over everywhere the list is read: matching, legacy
        /// matching, and counting orphans. The tags around it are still seen.
        /// </summary>
        [Fact]
        public void IgnoresANullTag()
        {
            var plan = TagPlanner.Plan(
                new[] { Room("room-1") },
                new[] { null, Tag("tag-a", "room-1"), Tag("tag-gone", "room-deleted", sourceMissing: true) },
                updateExisting: true);

            Assert.Equal("tag-a", Assert.Single(plan.Operations).ExistingTagId);
            Assert.Equal(1, plan.OrphanedTagCount);
        }
    }
}
