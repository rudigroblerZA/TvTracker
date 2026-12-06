# From viewers

Tips about a show or an episode written by people who watched it, with the ones most viewers found helpful first. The code calls these community insights. Unlike the other insights they are written by viewers, not computed.

![From viewers in the app](img/from-viewers.png)

## Where to find it

- The "From viewers" section on the show page, `/shows/{id}` (`section.community-insights`), above the next and latest episodes.
- The same section on an episode's page, with tips about that episode only.

## Who gets it

- Flag `community-insights`, **off** by default. No plan rule: when turned on, every plan gets it.
- Sign-in needed, to read and to write.

## What it shows

- **Heading** "From viewers" with the total number of tips, and "Tips about this show from people who watched it · the most helpful first." (on an episode: "Tips about this episode").
- **Each tip**: its text, who wrote it and when.
  - A tip marked as a spoiler is covered by "Spoiler · show it" until you reveal it; your own is always shown, with a "Spoiler" tag.
  - On other people's tips: a "Helpful" button with the count, and a flag button.
  - On your own: how many found it helpful, a "Delete" button, and, if it is hidden from others, why: "Only you see this until a moderator checks it", "Hidden after flags · waiting for a moderator" or "Removed by a moderator".
- **"Share a tip"**: a text box, a "Contains spoilers" checkbox, and the note "At least 10 characters. Links are held for a moderator to check."

## How it's worked out

- **Which tips**: those for this show with no episode (show page), or for this episode (episode page). Hidden tips are left out, except your own.
- **Order**: most "helpful" votes first, then newest. The first `InsightsShown` = 20 are returned. `Total` counts all that match.
- **Writing one**:
  - the text is trimmed and must be `InsightMinLength` = 10 to `InsightMaxLength` = 1,000 characters;
  - text with a blocked term is refused: "That contains words that aren't allowed here.";
  - at most `Moderation.PostsPerHour` = 20 posts an hour, counting comments, tips and suggested corrections together;
  - text with a link is saved but held: only its writer sees it until a moderator checks it.
- **Helpful**: one vote per person per tip. You cannot vote for your own tip, and a hidden tip cannot be voted on. The vote can be taken back.
- **Deleting**: only the writer can delete a tip; its votes and flags go with it.
- **Flagging** is shared with comments and is not behind this flag. Reasons: spoiler, abuse, spam, off-topic, wrong. You cannot flag your own post.

## When there's nothing to show

With no tips the section says "Nothing yet. Know something others should? A slow start, what to watch first, an episode not to skip." With the flag off the section is absent and the endpoints answer 404.

## API

On Ratings.API, signed in. All but the flag endpoint answer 404 while `community-insights` is off for the caller.

- `GET /api/v1/shows/{showId}/community-insights?episodeId={id}`: `episodeId` is optional. `200`:

```json
{ "total": 3, "insights": [ { "id": "…", "showId": "…", "episodeId": null, "displayName": "…", "text": "…",
    "isSpoiler": false, "helpful": 4, "votedHelpful": false, "isMine": false, "flaggedByMe": false,
    "hiddenReason": null, "createdAtUtc": "…" } ] }
```

- `POST /api/v1/shows/{showId}/community-insights` with `{ "episodeId": null, "text": "…", "isSpoiler": false }`: `201` with the tip; `400` for the length or a blocked term; `429` over the hourly limit.
- `DELETE /api/v1/community-insights/{id}`: `204`; `404` when it is not yours or does not exist.
- `PUT /api/v1/community-insights/{id}/helpful`: `204`; `404` for a missing or hidden tip; `400` for your own.
- `DELETE /api/v1/community-insights/{id}/helpful`: `204`.
- `POST /api/v1/community-insights/{id}/flag` with `{ "reason": "spoiler", "note": null }`.

## In the code

- `src/Services/Ratings/Ratings.API/Apis/CommunityApi.cs`: endpoints, limits, ordering.
- `src/Services/Ratings/Ratings.API/Services/Moderation.cs`: text checks, hourly limits, flag reasons.
- `src/Clients/TvTracker.UI/Components/CommunityInsightsSection.razor`, `Services/RatingsClient.cs` (`GetCommunityInsightsAsync`, `PostCommunityInsightAsync`, `DeleteCommunityInsightAsync`, `SetHelpfulAsync`), `Models/CommunityInsights.cs`, `Models/CommunityInsight.cs`.
- `src/Clients/TvTracker.UI/Pages/ShowPage.razor`, `Pages/EpisodePage.razor`: where it sits.
