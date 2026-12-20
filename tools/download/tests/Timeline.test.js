const {test} = require('node:test');
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const {runInNewContext} = require('node:vm');

// Exercise the browser script directly without a DOM or a media download.
const source = readFileSync(require.resolve('../src/Timeline.js'),'utf8');
const seek = runInNewContext(source+'\nresolveTimelineSeek');
const spans = [
    {start:2, end:3, part:0, offset:0},
    {start:3.009, end:4, part:0, offset:1.009},
    {start:6, end:7, part:1, offset:0.04}
];

test('a covered event keeps its exact playback offset',()=>{
    assert.deepEqual({...seek(spans,2.75,true)}, {part:0,offset:0.75,at:2.75});
    assert.equal(seek(spans,3.009,true).at,3.009);
});

test('only event jumps move forward across missing frames or parts',()=>{
    assert.deepEqual({...seek(spans,3,true)}, {part:0,offset:1.009,at:3.009});
    assert.equal(seek(spans,3.008956,true).at,3.009);
    assert.deepEqual({...seek(spans,4.75,true)}, {part:1,offset:0.04,at:6});
    assert.equal(seek(spans,0,true).at,2);
    assert.equal(seek(spans,3,false),null);
    assert.equal(seek(spans,7,true),null);
    assert.equal(seek([],1,true),null);
});

test('conflicting matches stay unavailable, including a tied next frame',()=>{
    const overlap = [...spans, {start:6.1,end:7,part:2,offset:0}];
    assert.equal(seek(overlap,6.2,true),null);
    assert.equal(seek(overlap,5,true).part,1);
    assert.equal(seek([...spans, {...spans[2],part:2}],5,true),null);
});
