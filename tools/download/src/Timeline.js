// Preview spans are sorted by session start, with exclusive ends. An event
// between frames can use the next decoded frame, even in another part. Keep
// free scrubbing exact and never choose between conflicting video matches.
function resolveTimelineSeek(intervals, at, allowNext) {
    let match = null;
    for (const span of intervals) {
        if (span.end <= at) continue;
        if (match) return span.start <= match.at ? null : match;
        if (span.start > at && !allowNext) return null;
        const target = Math.max(at,span.start);
        match = {part:span.part, offset:span.offset+(target-span.start), at:target};
    }
    return match;
}

function createTimeline($, api, currentPart, showPart) {
    const paths = {
        timeline: "M3 6h18M3 12h18M3 18h18M8 4v4m7 2v4m-5 2v4",
        pin: "M20 10c0 5-8 12-8 12S4 15 4 10a8 8 0 1 1 16 0ZM15 10a3 3 0 1 1-6 0 3 3 0 1 1 6 0Z",
        star: "m12 2 3 6.4 7 1-5 5 .9 7-5.9-3.2-6 3.2 1-7-5-5 7-1Z",
        search: "M18 10a8 8 0 1 1-16 0 8 8 0 1 1 16 0Zm-2 6 6 6",
        back: "M19 12H5m7-7-7 7 7 7", next: "m9 6 6 6-6 6", prev: "m15 6-6 6 6 6",
        minus: "M5 12h14", plus: "M5 12h14M12 5v14",
        replay: "M3 4v6h6M4 10a9 9 0 1 1 1 8M12 8v5l3 1",
        gap: "M3 3l18 18M6 6H3v13h14l4 2M11 5h5v5l5-3v9",
        flag: "M5 21V4c5-4 9 4 15 0v10c-6 4-10-4-15 0",
        done: "M4 13l5 5L20 6", dot: "M12 3 3 12l9 9 9-9Z"
    };
    const icon = name => `<svg class="i" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${paths[name]}"/></svg>`;
    const colors = [
        ["#8252bb","#efe5ff"],["#097d78","#dbf3ef"],["#cc435d","#ffe5e9"],
        ["#b36a0c","#fff0d7"],["#3569bc","#e3edff"],["#b04694","#fce3f6"],
        ["#378044","#e0f3dc"],["#705647","#f3eae1"]
    ];
    function node(tag, cls, content) {
        const el = document.createElement(tag);
        el.className = cls;
        if (content != null) el.textContent = content;
        return el;
    }
    const video = $('video'), review = node('div','hidden');
    review.id = 'review';
    // Only constant markup and built-in icons. All host-supplied labels go through textContent.
    review.innerHTML = `
      <div class="upper">
        <div class="player card">
          <div class="stage" id="stage"><div id="gap" hidden>${icon('gap')}<b id="gapTitle"></b><p id="gapNote"></p>
            <button class="pill" id="watchPart">Watch part separately</button></div></div>
          <div class="readout"><span id="stamp" class="numbers"></span>${icon('pin')}<span id="sync"></span>
            <button class="ic" id="previousEvent" title="Previous filtered event" aria-label="Previous event">${icon('prev')}</button>
            <button class="ic" id="nextEvent" title="Next filtered event" aria-label="Next event">${icon('next')}</button>
          </div>
        </div>
        <div class="card panel">
          <div class="panelHead">
            <div class="bar"><h2>Events</h2><span class="badge" id="total"></span><span class="spacer"></span>
              <button class="pill" id="high" aria-pressed="false" title="Highlights only">${icon('star')}Highlights</button>
              <select id="category" aria-label="Filter by category"></select>
            </div>
            <div class="bar"><label class="find">${icon('search')}<input type="search" id="findEvent" aria-label="Search events" placeholder="Search events or items"></label>
              <select id="area" aria-label="Filter by location"></select>
            </div>
          </div>
          <div id="events"></div>
        </div>
      </div>
      <div class="timeline card">
        <div class="bar"><h2>Timeline</h2><span class="mini numbers" id="end"></span><span class="spacer"></span>
          <button class="text" id="allCategories">Reset filters</button>
          <div class="zoom">
            <button class="ic" id="zoomOut" title="Zoom out" aria-label="Zoom out">${icon('minus')}</button>
            <button id="level" title="Show full session"></button>
            <button class="ic" id="zoomIn" title="Zoom in" aria-label="Zoom in">${icon('plus')}</button>
          </div>
        </div>
        <div class="tracks"><div id="labels"></div><div id="board" aria-label="Session timeline"></div></div>
        <div id="coverage" class="ruler"></div>
        <input id="window" aria-label="Pan timeline" type="range" min="0" step="0.1" hidden>
        <p id="coverageLabel"></p>
      </div><div id="tlTip" hidden></div>`;
    $('playback').before(review);
    const back = node('button','','←  All playtests'), open = node('button','','View timeline');
    back.id = 'backList'; open.id = 'openTimeline';
    $('title').before(back); $('meta').after(open);
    const board = $('board'), list = $('events'), tip = $('tlTip');
    let job, data, categories, visible, active, chosen, t, end, start, scale, highlights, generation = 0;
    let pending = null, landing, drag, lastDrawn, grouped, playingBefore, frame, intervals, partSpans;
    const time = value => {
        const s = Math.max(0,Math.floor(value)), pad = n => String(n).padStart(2,'0');
        return (s >= 3600 ? Math.floor(s/3600)+':' : '') + pad(Math.floor(s/60)%60) + ':' + pad(s%60);
    };
    const percent = n => n*100+'%';
    const width = () => end/scale;
    const relative = at => (at-start)/width();
    const clamp = (v, max) => Math.max(0,Math.min(max,v));
    function style(el, category) {
        const [color,tint] = colors[categories.indexOf(category)%colors.length];
        el.style.setProperty('--color',color);
        el.style.setProperty('--tint',tint);
        return el;
    }
    function mode(show) {
        document.body.classList.toggle('reviewing',show);
        review.classList.toggle('hidden',!show);
        back.hidden = !show;
        open.hidden = show || !data;
        video.hidden = show && !$('gap').hidden;
        const parent = show ? $('stage') : $('playback');
        if (video.parentNode !== parent) parent.prepend(video);
        if (show) { draw(); update(t,chosen,true); }
    }
    back.onclick = () => { mode(false); video.pause(); };
    open.onclick = () => { mode(true); sync(); };
    function reset() {
        generation++;
        cancelAnimationFrame(frame);
        job = data = chosen = pending = landing = drag = null;
        $('gap').hidden = true;
        tip.hidden = true;
        mode(false);
        list.replaceChildren();
        board.replaceChildren();
    }
    reset();
    async function load(next) {
        reset();
        if (!next.result.eventCount) return;
        const id = generation;
        try {
            const result = await api('timeline/'+next.id);
            if (id !== generation) return;
            job = next;
            data = result;
            const starts = new Map();
            data.events.forEach((e,i) => {
                e.at = e.milliseconds/1000;
                e.index = i;
                if (!e.span) return;
                const key = e.category + '|' + e.span.slice(1);
                if (e.span[0] === '+') starts.set(key,e);
                else if (starts.has(key)) {
                    const first = starts.get(key);
                    first.until = e.at;
                    e.since = first.at;
                    starts.delete(key);
                }
            });
            categories = [...new Set(data.events.map(e=>e.category))];
            const areas = [...new Set(data.events.map(e=>e.area))];
            const custom = new Option('Custom');
            custom.hidden = custom.disabled = true;
            $('category').replaceChildren(new Option('All categories',''),...categories.map(c=>new Option(c,c)),custom);
            $('area').replaceChildren(new Option('All locations',''),...areas.map(a=>new Option(a,a)));
            intervals = data.spans.filter(s=>job.result.parts[s.part]?.preview);
            partSpans = job.result.parts.map(()=>[]);
            for (const s of intervals) partSpans[s.part].push(s);
            end = Math.max(1, Math.ceil(data.events.at(-1).at), ...partSpans.map(ss=>Math.ceil(ss.at(-1)?.end||0)));
            scale = 1; start = 0;
            t = intervals[0]?.start ?? data.events[0].at;
            clearFilters();
            mode(true);
            if (!intervals.length) missing();
            else sync();
        } catch {
            if (id !== generation) return;
            reset();
            $('error').textContent = 'The event timeline could not be read. Original downloads are still available.';
            $('error').classList.remove('hidden');
        }
    }

    function clearFilters() {
        highlights = false;
        active = new Set(categories);
        $('area').value = $('category').value = $('findEvent').value = '';
        filter();
    }
    function filter() {
        const q = $('findEvent').value.trim().toLowerCase(), area = $('area').value;
        visible = data.events.filter(e => active.has(e.category) && (!highlights || e.highlight) &&
            (!area || e.area === area) && [e.title,e.area,e.detail,e.category].join(' ').toLowerCase().includes(q));
        $('category').value = active.size === 1 ? [...active][0] : '';
        if (active.size !== categories.length && active.size !== 1) {
            $('category').lastChild.textContent = active.size+' categories';
            $('category').selectedIndex = categories.length+1;
        }
        $('high').classList.toggle('on', highlights);
        $('high').setAttribute('aria-pressed', String(highlights));
        $('total').textContent = visible.length === data.events.length ? visible.length : `${visible.length} / ${data.events.length}`;
        if (!visible.includes(chosen)) chosen = undefined;
        draw();
        update(t, chosen, true);
    }
    $('high').onclick = () => { highlights = !highlights; filter(); };
    $('area').onchange = $('findEvent').oninput = filter;
    $('category').onchange = e => { active = new Set(e.target.value ? [e.target.value] : categories); filter(); };
    $('allCategories').onclick = clearFilters;
    function renderList() {
        list.replaceChildren();
        if (!visible.length) {
            const empty = node('div','empty','No matching events');
            const button = node('button','pill','Reset filters');
            button.onclick = clearFilters;
            empty.append(node('p','','Try another location or search term.'),button);
            list.append(empty);
            return;
        }
        // Bound the DOM even with thousands of events. Earlier/later pages remain reachable.
        let from = Math.max(0,visible.indexOf(chosen)-35), to = Math.min(visible.length,from+90);
        function more(before) {
            const count = before ? from : visible.length-to;
            if (!count) return;
            const button = node('button','pill',count+(before ? ' earlier' : ' later'));
            button.onclick = () => {
                const top = list.scrollHeight;
                button.remove();
                if (before) {
                    const old = from; from = Math.max(0,from-90);
                    for (let i=old-1;i>=from;i--) list.prepend(row(visible[i]));
                    more(true); list.scrollTop += list.scrollHeight-top;
                } else {
                    const old = to; to = Math.min(visible.length,to+90);
                    for (let i=old;i<to;i++) list.append(row(visible[i]));
                    more(false);
                }
            };
            if (before) list.prepend(button); else list.append(button);
        }
        for (const e of visible.slice(from,to)) list.append(row(e));
        more(true); more(false);
        const selected = list.querySelector('.active');
        list.scrollTop = selected ? selected.offsetTop-list.firstElementChild.offsetTop - Math.max(0,(list.clientHeight-selected.offsetHeight)/2) : 0;
    }
    function row(e) {
        const selected = chosen === e;
        const el = style(node('div','row'+(selected?' active':'')),e.category);
        const button = node('button','summary'), shape = node('span','sq');
        shape.innerHTML = icon(e.span.startsWith('+')?'flag':e.span.startsWith('-')?'done':e.highlight?'star':'dot');
        const title = node('span','title',e.title);
        title.append(node('small','',e.category+'  ·  '+e.area));
        button.append(shape,title,node('time','',time(e.at)));
        button.onclick = () => seek(e.at,e);
        el.append(button);
        if (selected) {
            const duration = e.until != null ? e.until-e.at : e.since != null ? e.at-e.since : null;
            const detail = node('div','details',[e.detail, duration!=null ? time(duration)+' elapsed' : ''].filter(Boolean).join(' · '));
            const pos = node('span','loc numbers');
            pos.innerHTML = icon('pin');
            pos.append(`X ${e.x}   ·   Y ${e.y}   ·   Z ${e.z}`);
            detail.append(pos);
            if (intervals.length || duration != null) {
                const bar = node('div','bar');
                if (intervals.length) {
                    const lead = node('button','pill');
                    lead.innerHTML = icon('replay')+'10s before';
                    lead.onclick = () => seek(Math.max(0,e.at-10));
                    bar.append(lead);
                }
                if (duration != null) {
                    const jump = node('button','pill',e.until!=null?'Jump to end':'Jump to start');
                    jump.onclick = () => seek(e.until??e.since,visible.find(other=>other.category===e.category &&
                        other.at===(e.until??e.since) && other.span.slice(1)===e.span.slice(1)));
                    bar.append(jump);
                }
                detail.append(bar);
            }
            el.append(detail);
        }
        return el;
    }
    function draw() {
        if (!data || !board.clientWidth) return;
        const pixels = board.clientWidth;
        lastDrawn = pixels;
        board.replaceChildren();
        $('labels').replaceChildren();
        $('end').textContent = time(end);
        $('level').textContent = scale === 1 ? 'Full' : scale+'×';
        $('zoomOut').disabled = scale===1;
        $('zoomIn').disabled = width()<=8;
        $('window').hidden = scale===1;
        $('window').max = end-width();
        $('window').value = start;
        const axis = node('div','axis'), strip = node('div','strip');
        board.append(axis,strip);
        const ticks = Math.max(2,Math.min(12,Math.floor(pixels/92),Math.floor(width())));
        for (let i=0;i<=ticks;i++) {
            const tick = node('span','tick',time(start+i/ticks*width())), line = node('span','tickline');
            tick.style.left = line.style.left = percent(i/ticks);
            if (i===0 || i===ticks) tick.style.transform = i ? 'translateX(-100%)' : 'none';
            axis.append(tick); board.append(line);
        }
        // Location bands run from the first observed event in a place to the next change.
        const zones = [];
        for (const e of data.events) if (zones.at(-1)?.area !== e.area) zones.push(e);
        for (const [i,e] of zones.entries()) {
            const left = Math.max(0,relative(e.at)), right = Math.min(1,relative(zones[i+1]?.at??end));
            if (right<=left) continue;
            const band = node('button','zone',(right-left)*pixels>60 ? e.area : '');
            band.style.left = percent(left);
            band.style.width = percent(right-left);
            band.style.padding = (right-left)*pixels>60 ? '0 8px' : '0';
            band.dataset.hint = `${time(e.at)}  ${e.area} · Jump to first event`;
            band.ariaLabel = band.dataset.hint;
            band.onclick = () => seek(e.at,visible.includes(e)?e:undefined);
            strip.append(band);
        }
        grouped = [];
        for (const c of categories) {
            const on = active.has(c), events = visible.filter(e=>e.category===c);
            const label = style(node('button','lane'+(on?'':' disabled')),c);
            label.append(node('span','swatch'),node('span','name',c),node('span','n',events.length));
            label.setAttribute('aria-pressed',String(on));
            label.title = (on?'Hide ':'Show ')+c;
            label.onclick = () => { if (on) active.delete(c); else active.add(c); filter(); };
            $('labels').append(label);
            const lane = node('div','track'+(on?'':' off'));
            board.append(lane);
            const groups = [];
            for (const e of events) {
                if (relative(e.until??e.at)<0 || relative(e.at)>1) continue;
                const x = clamp(relative(e.at),1), prev = groups.at(-1);
                if (!e.until && prev && !prev.span && (x-prev.x)*pixels<19) prev.items.push(e);
                else groups.push({x,items:[e],span:e.until!=null});
            }
            for (const g of groups) {
                const e=g.items[0], many=g.items.length>1;
                const mark=style(node('button','mark'),c);
                mark.style.left=percent(g.x);
                if (g.span) {
                    mark.classList.add('duration');
                    const w = Math.min(1,relative(e.until))-g.x;
                    mark.style.width=percent(w);
                    if (w*pixels>43) mark.append(time(e.until-e.at));
                } else {
                    if (many) mark.classList.add('bundle');
                    else if (e.highlight) mark.classList.add('key');
                    mark.append(node('span','',many?g.items.length:''));
                }
                mark.dataset.hint=g.items.slice(0,4).map(m=>`${time(m.at)}  ${m.title}`).join('\n')+
                    (many?'\n'+g.items.length+' events · Click to zoom':'\n'+e.area);
                mark.ariaLabel=c+' · '+mark.dataset.hint;
                mark.onclick=()=>{
                    tip.hidden=true;
                    seek(e.at,e);
                    if (many && width()>8) zoom(2);
                };
                lane.append(mark);
                grouped.push({mark,items:g.items});
            }
        }
        const needle = node('div','');
        needle.id='needle'; needle.append(node('time',''));
        board.append(needle);
        const coverage = $('coverage');
        coverage.replaceChildren();
        coverage.hidden = !intervals.length;
        let tail = -1, bar;
        for (const s of intervals) {
            const left = Math.max(0,relative(s.start)), right = Math.min(1,relative(s.end));
            if (right<=left) continue;
            // Visually merge subpixel gaps only. Seeking uses the original spans.
            if (!bar || (left-tail)*pixels>=1) {
                bar=node('i',''); bar.style.left=percent(left); coverage.append(bar);
            }
            tail = Math.max(right,tail);
            bar.style.width=percent(tail-parseFloat(bar.style.left)/100);
        }
        $('coverageLabel').textContent = intervals.length
            ? 'Estimated video sync · Stripes show gaps · Drag to scrub'
            : 'Event times from the recorder · No synchronized preview';
        moveNeedle();
    }
    function moveNeedle() {
        if (!$('needle')) return;
        const x = relative(t);
        $('needle').hidden = x<0 || x>1;
        $('needle').style.left=percent(x);
        $('needle').firstChild.textContent=time(t);
        board.querySelectorAll('.tick').forEach(el=>{
            el.style.opacity = Math.abs(parseFloat(el.style.left)/100-x)*board.clientWidth<61 ? 0 : 1;
        });
        for (const g of grouped) g.mark.classList.toggle('chosen',g.items.includes(chosen));
    }
    function zoom(multiplier) {
        scale = multiplier ? Math.max(1,scale*multiplier) : 1;
        start = clamp(t-width()/2,end-width());
        draw();
    }
    $('zoomIn').onclick=()=>zoom(2);
    $('zoomOut').onclick=()=>zoom(.5);
    $('level').onclick=()=>zoom(0);
    $('window').oninput=e=>{start=Number(e.target.value);draw();};
    new ResizeObserver(()=>{if (board.clientWidth && board.clientWidth!==lastDrawn) draw();}).observe(board);
    function atPointer(e) {
        const rect=board.getBoundingClientRect();
        return start+clamp((e.clientX-rect.left)/rect.width,1)*width();
    }
    board.onpointerdown=e=>{
        if (e.button!==0 || e.target.closest('button')) return;
        drag=e.pointerId;
        playingBefore=!video.paused;
        board.setPointerCapture(drag);
        video.pause();
        tip.hidden=true;
        seek(atPointer(e));
    };
    board.onpointermove=e=>{
        if (drag!=null) {
            const at=atPointer(e);
            cancelAnimationFrame(frame);
            frame=requestAnimationFrame(()=>seek(at));
            return;
        }
        tip.textContent=e.target.closest('[data-hint]')?.dataset.hint || time(atPointer(e));
        tip.hidden=false;
        tip.style.left=clamp(e.clientX+10,innerWidth-tip.offsetWidth-12)+'px';
        tip.style.top=Math.max(8,e.clientY-tip.offsetHeight-12)+'px';
    };
    board.onpointerleave=()=>tip.hidden=true;
    board.onpointerup=e=>{
        if (e.pointerId!==drag) return;
        cancelAnimationFrame(frame);
        drag=null;
        seek(atPointer(e),undefined,playingBefore);
    };
    board.onpointercancel=()=>{cancelAnimationFrame(frame);drag=null;};
    function update(at, selected, force=false) {
        t=at;
        const before=chosen;
        chosen=selected ?? visible.findLast(e=>e.at<=t);
        $('stamp').textContent=time(t);
        const area=data.events.findLast(e=>e.at<=t)?.area;
        $('sync').textContent=area||'Session start';
        if (landing && landing.event === chosen) {
            const ms=(landing.at-t)*1000;
            const delay=ms<1?'<1 ms':ms<1000?Math.round(ms)+' ms':(ms/1000).toFixed(2)+' s';
            $('sync').textContent='Next frame · '+delay+' later · '+area;
        }
        if (before!==chosen || force) renderList();
        const index=visible.indexOf(chosen);
        $('previousEvent').disabled=index<0 || (index===0 && chosen.at===t);
        $('nextEvent').disabled=index+1>=visible.length;
        if ((relative(t)<0 || relative(t)>1) && !drag) {
            start=clamp(t-width()/2,end-width());draw();
        }
        moveNeedle();
    }
    $('previousEvent').onclick=()=>{
        const e=chosen.at<t-.25?chosen:visible[visible.indexOf(chosen)-1]??chosen;
        seek(e.at,e);
    };
    $('nextEvent').onclick=()=>{const e=visible[visible.indexOf(chosen)+1];seek(e.at,e);};

    function missing() {
        landing=null;
        video.pause();
        video.hidden=true;
        $('gap').hidden=false;
        $('watchPart').hidden=!job.result.parts[currentPart()]?.preview;
        $('gapTitle').textContent=intervals.length?'No footage at '+time(t):'Event timeline only';
        $('gapNote').textContent=intervals.length?'No unique video match. The event and its position are still available.':
            job.result.parts.length?'Video timing is unavailable.':'Download the recording to check for matching footage.';
    }
    function partChanged() {
        pending=landing=null;
        video.hidden=false;
        $('gap').hidden=true;
    }
    $('watchPart').onclick=()=>{
        partChanged();
        sync();
        video.play().catch(()=>{});
    };
    function seek(at,event,resume=!video.paused) {
        const target=resolveTimelineSeek(intervals,at,!!event);
        pending=landing=null;
        if (!target) { update(at,event); missing(); return; }
        if (currentPart()!==target.part) showPart(target.part);
        if (target.at>at) landing={...target,event};
        update(at,event);
        $('gap').hidden=true;
        video.hidden=false;
        pending={...target,resume};
        applySeek();
    }
    function applySeek(){
        if (!pending || video.readyState<1 || pending.part!==currentPart()) return;
        const {offset,resume}=pending;
        pending=null;
        if (offset<0 || offset>=video.duration) { missing(); return; }
        video.currentTime=offset;
        if (resume) video.play().catch(()=>{});
    }
    function sync() {
        if (!data || review.classList.contains('hidden') || drag!=null || pending || video.hidden || video.readyState<1) return;
        const local=video.currentTime;
        // Keep the original marker and its timing note through seeked/timeupdate.
        // Once playback advances, follow the video clock as usual.
        if (landing && Math.abs(local-landing.offset)<.001) return;
        landing=null;
        const matches=partSpans[currentPart()]?.filter(s=>s.offset<=local && local<s.offset+s.end-s.start)??[];
        if (matches.length===1) {
            const s=matches[0];
            // A boss attempt can end in the same millisecond as a death. Keep
            // the clicked event selected through the video's seek rounding.
            const at=Math.round((s.start+local-s.offset)*1000)/1000;
            update(at,chosen?.at===at?chosen:undefined);
        } else {
            $('sync').textContent='Video time unmapped';
            $('needle').hidden=true;
        }
    }
    video.addEventListener('loadedmetadata',applySeek);
    video.addEventListener('timeupdate',sync);
    video.addEventListener('seeked',sync);
    return {reset,load,partChanged};
}
