"""Study 38 preservation inputs for declarations requiring library objects."""
import importlib
import random
import sys
from pathlib import Path


def load38(file, name):
    parts = file.with_suffix('').parts[1:]
    if parts[0] == 'src':
        sys.path[:0] = ['croniter/src', str(Path(__file__).resolve().parents[3]/'artifacts/upstream/deps38')]
        parts = parts[1:]
    return getattr(importlib.import_module('.'.join(parts)), name)


def probe38(repo, name, fn, args):
    value = args[0]
    if repo == 'croniter':
        from croniter import croniter
        if name == 'croniter':
            return fn('* * * * *', value).get_next(float)
        if name == 'HashExpander':
            return fn(croniter).do(value, hash_id=b'sample')
        if name == 'croniter_range':
            return list(fn(value, value+120, '* * * * *', ret_type=float))
        return str(fn(value))
    if repo == 'pypdf':
        from pypdf import PdfWriter
        from pypdf.generic import NameObject, TextStringObject
        if name == 'ViewerPreferences':
            prefs = fn()
            prefs.num_copies = value
            return int(prefs.num_copies)
        if name == 'DocumentInformation':
            info = fn()
            info[NameObject('/Title')] = TextStringObject(value)
            return info.title
        writer = PdfWriter()
        writer.add_blank_page(value, 30)
        return float(fn.get_page(writer, 0).mediabox.width)
    if repo == 'pyparsing':
        if name == 'ParseException':
            return str(fn(value, 0, 'unexpected'))
        if name == 'ParseResults':
            return fn([value]).asList()
        if name == 'delimited_list':
            return fn(value).parse_string(value+','+value).as_list()
        return fn(value).parseString('abc' if name == 'CharsNotIn' else value+','+value).asList()
    if repo == 'networkx':
        import networkx as nx
        graph = nx.path_graph(value)
        nx.set_edge_attributes(graph, 1, 'weight')
        if name == '_convert_multigraph':
            return sorted(fn(nx.MultiGraph(graph), 'weight', False).edges(data='weight'))
        if name == '_neighbor_weights':
            return fn({1:value,2:1},{1:0,2:0})
        if name == '_one_level':
            groups = fn(graph,graph.size(),[{i} for i in graph],seed=random.Random(2))[0]
        elif name == 'louvain_partitions':
            return [[sorted(g) for g in part] for part in fn(graph, seed=2)]
        else:
            groups = fn(graph,seed=2)
        return [sorted(g) for g in groups]
    if name == 'cmd_bump':
        from argparse import Namespace
        return fn(Namespace(version=value, bump='minor'))
    if name == 'SequenceTextWrapper':
        return fn(width=value).wrap('one two three')
    if name == 'TerminalOverrides':
        return fn(((value,value+1),),(),(),(),(),())
    if name == '_HyperlinkResult':
        from wcwidth._clip import _HyperlinkAction
        return fn(_HyperlinkAction.EMPTY, close_end=value)._replace(action='EMPTY')
    if name == '_process_hyperlink':
        from wcwidth.hyperlink import HyperlinkParams
        opening = '\x1b]8;;https://example.org\x07'
        result = fn(opening+value+'\x1b]8;;\x07',0,4,' ',8,1,False,'parse',
                    params=HyperlinkParams.parse(opening),match_end=len(opening),col=0)
        return result._replace(action=result.action.name)
    if name in ('_clip_simple', '_clip_painter'):
        options = {'strict':False} if name == '_clip_simple' else {}
        return fn(value,0,3,propagate_sgr=False,ambiguous_width=1,term_program=False,
                  fillchar=' ',tabsize=8,control_codes='parse',**options)[0]
    return fn(*args)
