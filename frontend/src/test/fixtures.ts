import type { FrontDto, GeoAreaDto, GeoNodeDto, LeanCountDto, StoryCard, StoryDetailDto } from '../api/types'

export const card = (
  id: string,
  title: string,
  publishers = 1,
  leans: LeanCountDto[] = [{ lean: 'Unrated', publications: publishers }],
): StoryCard => ({
  id,
  title,
  summary: `${title} summary`,
  last: '2026-12-13T16:45:00+00:00',
  publishers,
  places: [{ code: 826, name: 'United Kingdom' }],
  image: null,
  leans,
})

export const front: FrontDto = {
  justIn: card('aaaaaaaaaaa1', 'Just in story'),
  lead: [
    card('aaaaaaaaaaa2', 'Lead story one', 3, [
      { lean: 'Left', publications: 1 },
      { lean: 'Centre', publications: 1 },
      { lean: 'Unrated', publications: 1 },
    ]),
    card('aaaaaaaaaaa3', 'Lead story two', 2),
  ],
  latest: [card('aaaaaaaaaaa4', 'Latest story')],
  mostCovered: [],
  limitedCoverage: [card('aaaaaaaaaaa5', 'Lonely story')],
}

export const story: StoryDetailDto = {
  id: 'bbbbbbbbbbb1',
  title: 'Explosion at factory',
  summary: 'Officials say many were hurt.',
  first: '2026-12-12T11:33:13+00:00',
  last: '2026-12-13T15:59:39+00:00',
  publishers: 2,
  image: {
    url: 'https://upload.wikimedia.org/x.jpg',
    source: 'https://commons.wikimedia.org/wiki/File:X.jpg',
    title: 'Factory',
    artist: 'Jane Doe',
    license: 'CC BY-SA 4.0',
    licenseUrl: 'https://creativecommons.org/licenses/by-sa/4.0',
    publisher: null,
  },
  places: [{ code: 688, name: 'Serbia', confidence: 'headline' }],
  items: [
    {
      url: 'https://a.example/1',
      title: 'Blast rips through factory',
      summary: 'Many hurt.',
      publisher: 'Paper A',
      feedType: 'secondary',
      lean: 'Unrated',
      leanSource: null,
      published: '2026-12-12T11:33:13+00:00',
      retrieved: '2026-12-13T17:00:52+00:00',
      wire: null,
      history: [{ title: 'Explosion reported', until: '2026-12-12T12:00:00+00:00' }],
    },
    {
      url: 'https://b.example/2',
      title: 'Factory explosion kills several',
      summary: 'Several dead.',
      publisher: 'Paper B',
      feedType: 'secondary',
      lean: 'Unrated',
      leanSource: null,
      published: null,
      retrieved: '2026-12-13T17:00:52+00:00',
      wire: 'Reuters',
      history: [],
    },
  ],
  leans: [
    { lean: 'Left', publications: 0, items: [] },
    {
      lean: 'Unrated',
      publications: 2,
      items: [
        { publisher: 'Paper A', leanSource: null, url: 'https://a.example/1', title: 'Blast rips through factory' },
        { publisher: 'Paper B', leanSource: null, url: 'https://b.example/2', title: 'Factory explosion kills several' },
      ],
    },
  ],
  primarySources: [],
  otherSources: [],
  wires: ['Reuters'],
  overview: { enabled: true, points: null },
}

export const geoTree: GeoNodeDto[] = [
  { code: 150, name: 'Europe', isCountry: false, children: [{ code: 154, name: 'Northern Europe', isCountry: false, children: [] }] },
]

export const geoArea: GeoAreaDto = {
  area: { code: 154, name: 'Northern Europe', isCountry: false, m49: '154' },
  chain: [
    { code: 150, name: 'Europe' },
    { code: 154, name: 'Northern Europe' },
  ],
  children: [{ code: 826, name: 'United Kingdom' }],
  front,
}
